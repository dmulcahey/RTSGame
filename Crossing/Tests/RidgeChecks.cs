#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;

namespace Crossing
{
    public sealed partial class Duel
    {
        // One evaluation at a fixed cursor. Never retain a poll through an
        // order, a step, an edit or a perspective change.
        internal sealed class ScenarioPoll
        {
            private readonly Duel game;
            private readonly int seat;
            private DuelView? view;
            private Contact? last;
            internal bool Projected => view != null;
            internal DuelView View => view ??= game.View(seat);

            internal ScenarioPoll(Duel game,int seat)
            {
                if (!game.IsParticipantSeat(seat)) throw new ArgumentOutOfRangeException(nameof(seat));
                this.game=game;
                this.seat=seat;
            }

            internal int OwnCount(Hull? kind)
            {
                int count=0;
                foreach (var u in game.units.ForSeat(seat).Actors)
                    if ((!kind.HasValue || u.Kind==kind) && game.RidgeVisible(seat,u)) count++;
                return count;
            }

            internal Contact First(Hull kind)
            {
                foreach (var u in game.units.ForSeat(seat).Actors)
                    if (u.Kind==kind && game.RidgeVisible(seat,u)) return Actor(u.Id)!;
                throw new InvalidOperationException($"Ridge tick {game.Tick}, seat {seat} has no {kind}");
            }

            internal Contact? Actor(int id)
            {
                if (view != null) return view.ReportedContact(id);
                if (last?.Id == id) return last;
                var actor=game.Find(id);
                if (actor == null) return null;
                // Visibility, sighting history, target redaction and wreck
                // access always come from the complete authorized projection.
                if (actor.Seat != seat || actor.FiringAt >= 0 || actor.AttackId >= 0 || actor.RepairId >= 0 ||
                    actor.State == Work.Salvage || actor.Kind == Hull.Clinic)
                    return View.ReportedContact(id);
                if (!game.RidgeVisible(seat,actor)) return null;
                var row=game.DescribeActor(actor,seat);
                game.GridBudgetFor(seat,game.gridPreview);
                if (game.gridPreview.Held.TryGetValue(id,out var held)) row.GridHeld=held;
                row.Close();
                return last=row;
            }
        }
    }

    // Only authorized seat facts and normal match orders drive these checks.
    // Coordinates are signed wire mm. An actor ID is never an index in a view.
    public static partial class DuelChecks
    {
        private const int Rate = Duel.Rate;
        private static readonly Directive Ready = new Directive(Maneuver.Commit, 1);

        private static void SaveRuleReference()
        {
            string? target = Environment.GetEnvironmentVariable("CROSSING_RULE_REFERENCE");
            if (string.IsNullOrEmpty(target)) return;
            if (!Path.IsPathFullyQualified(target)) throw new ArgumentException("Expected an absolute rule export directory.");
            string dir = ScenarioFiles.DirectoryFor(target);
            if (Directory.EnumerateFileSystemEntries(dir).Any()) throw new IOException("Rule export directory must be empty.");
            NetworkChecks.CheckWireLabel();
            var settings = RidgeConfig.Standard;
            var catalogue = new System.Text.StringBuilder();
            catalogue.AppendLine("index\tgroup\tkey\tlabel\tvalue\tmin\tmax\tstep\tlive\tunit");
            for (int i = 0; i < RidgeConfig.Count; i++)
            {
                var field = RidgeConfig.Setting(i);
                catalogue.AppendLine($"{i}\t{field.Group}\t{field.Key}\t{field.Label}\t{settings[i]}\t{field.Min}\t{field.Max}\t{field.Step}\t{field.Live}\t{field.Suffix}");
            }
            byte[] table = System.Text.Encoding.UTF8.GetBytes(catalogue.ToString());
            byte[] rules = System.Text.Encoding.UTF8.GetBytes(settings.ExportText());
            ScenarioFiles.Save(Path.Combine(dir, "catalogue.tsv"), table);
            ScenarioFiles.Save(Path.Combine(dir, "rules.txt"), rules);
            Require(RidgeConfig.TryImportText(File.ReadAllText(Path.Combine(dir, "rules.txt")), out var read, out _) &&
                read.Digest == settings.Digest && read.Encode() == settings.Encode() &&
                read.Equals(settings), "Exported rule reference disagrees with gameplay");
            // Private receipt last. Only the two player-facing files belong in a guide.
            ScenarioFiles.Write(dir, "reference.json", new {
                schema = 1, version = RidgeConfig.Version, protocol = NetworkChecks.WireLabel, count = RidgeConfig.Count,
                catalogue = ScenarioFiles.Hash(table).ToLowerInvariant(), rules = ScenarioFiles.Hash(rules).ToLowerInvariant()
            });
        }

        internal static void RidgeFocus()
        {
            SaveRuleReference();
            foreach (var probe in FocusProbes()) Scenario.Probe(probe);
            Scenario.Probe(CheckAllDoctrines);
        }

        // The host keeps its ordered session and privileged reference export.
        // Local probes each owned a separate recorded duel before partitioning.
        internal static IEnumerable<Action> FocusProbes()
        {
            yield return RuleCatalogue;
            foreach (var probe in RidgeSystems()) yield return probe;
            yield return RidgeRepairs;
        }

        private static IEnumerable<Action> RidgeSystems()
        {
            yield return RidgeAdmin;
            yield return RidgeAdminV2;
            yield return StandingChecks;
            yield return ShelterChecks;
            yield return GridChecks;
            yield return RecoveryEdges;
            yield return TerminalVolley;
            yield return PassageChecks;
            yield return EngineeringChecks;
            yield return AIEngineeringChecks;
            yield return EscortChecks;
            yield return GuardScreen;
            yield return CombinedOrders;
            yield return FieldProjectChecks;
            yield return LiveCommitments;
            yield return LiveScopes;
            yield return ScopeEffects;
            yield return SpacingChecks;
            yield return MixedPassage;
            yield return JobClaims;
            yield return TrainingChecks;
            yield return CrewChecks;
            yield return SupplyProof;
            yield return FieldDecisions;
            yield return StandingInteractions;
            yield return DelegatedSupply;
            yield return WorkLanes;
            yield return FieldAngles;
            yield return LastWatch;
            yield return MagazineChecks;
            yield return RetakeChecks;
            yield return OpponentDecisions;
            yield return RememberedConstruction;
            yield return ElevatedDefence;
            yield return DetectorService;
            yield return Woodland;
            yield return BrokenSupply;
            yield return HiddenOre;
            yield return DepositBudgets;
            yield return ResourceOrderParity;
            yield return ResourceKnowledgeChecks;
            yield return ContestedSupply;
            yield return ContestedDelivery;
            yield return ResourceAIKnowledge;
            yield return ObstructedConstruction;
            yield return PlayOrders;
            yield return RidgeHarvest;
            yield return RidgeProduction;
        }

        private static void RidgeMatch() => Checks.RunFamilies("DUEL_MANAGED");

        internal static IEnumerable<Checks.Family> MatchFamilies()
        {
            yield return Checks.Family.Probe(DefaultOpening);
            yield return Checks.Family.Probe(RidgeOpening);
            foreach (var probe in RidgeSystems())
            {
                if (probe == RetakeChecks)
                {
                    foreach (var item in RetakeFamilies()) yield return item;
                }
                else yield return Checks.Family.Probe(probe);
            }
            yield return Checks.Family.Probe(RidgeTraffic);
            yield return Checks.Family.Probe(RidgeExtremes);
            yield return Checks.Family.Probe(CheckRidgeCapacity, "RidgeCapacity");
            yield return Checks.Family.Probe(RidgeRetraining);
            yield return Checks.Family.Probe(RidgeRepairs);
            foreach (bool finish in new[] { false, true })
                yield return Checks.Family.Siege(RidgeSiege, finish);
            yield return Checks.Family.Probe(RidgeTrade);
            yield return Checks.Family.Probe(RidgeOpponent);
        }

        private static RidgeConfig Preset(params (int Index, int Value)[] changes)
        {
            int[] values = RidgeConfig.Standard.ToArray();
            foreach (var change in changes) values[change.Index] = change.Value;
            Require(RidgeConfig.TryCreate(values, out var config), "Invalid Ridge test preset");
            return config;
        }

        // Deliberately stage the surveyed pads for the fixed-coordinate rules checks.
        private static Duel Match(RidgeConfig? config = null, bool solo = false)
        {
            var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, config, solo, freePlacement:false);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready) && d.AllActiveSeatsReady, "Ridge readiness");
            return d;
        }

        // Use the same occupied building footprints and crew positions as a fresh game.
        private static Duel DeployedMatch(RidgeConfig? config = null, bool solo = false)
        {
            var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, config, solo);
            Require(d.Apply(0, Ready) && d.Apply(1, Ready) && d.AllActiveSeatsReady, "Deployment readiness");
            return d;
        }

        private static Contact Actor(Duel d, int seat, int id) =>
            new Duel.ScenarioPoll(d,seat).Actor(id) ??
            throw new InvalidOperationException($"Ridge tick {d.Tick}, seat {seat} lost actor {id}");

        private static Contact Own(Duel d, int seat, Hull kind) =>
            new Duel.ScenarioPoll(d,seat).First(kind);

        private static void Order(Duel d, int seat, Maneuver action, int id, int x = 0, int y = 0) =>
            Scenario.Order(d, seat, new Directive(action, id, x, y));

        private static void March(Duel d, int seat, int id, (int X, int Y) p) =>
            Order(d, seat, Maneuver.March, id, p.X, p.Y);

        private static bool At(Contact u, (int X, int Y) p) => (u.X, u.Y) == p;

        private static void Until(Duel d, int budget, Func<bool> done, string reason) =>
            Scenario.Until(d, budget, done, reason);

        // Use the surveyed route and the configured faction speed. Allow the
        // existing scenario budget for local traffic and arrival interactions.
        private static int TravelTicks(Duel d, int seat, int id, (int X, int Y) goal)
        {
            var view = d.View(seat);
            var actor = view.ReportedContact(id) ?? throw new InvalidOperationException($"Missing traveler {id}");
            double length = SurveyRoute(view.Layout, (actor.X, actor.Y), goal);
            return (int)Math.Ceiling(length * Duel.Rate / view.Config.Speed(actor.Kind, view.Own));
        }

        private static void DefaultOpening()
        {
            var d = Scenario.Open(Arena.Ridge, Side.Custodians, Side.FarShore);
            for (int seat = 0; seat < RidgeCapacity.PairedSeats; seat++)
            {
                var view = d.View(seat);
                var hq = Own(d, seat, Hull.Base);
                var plan = RidgeHomestead.Survey(view, hq.X, hq.Y);
                int home = RidgeLayout.HomeNode(view.HomePad);
                int rival = RidgeLayout.HomeNode(d.View(1 - seat).HomePad);
                Require(view.Layout.FreePlacement && plan.Allowed &&
                    At(Own(d, seat, Hull.Lead), plan.Crew[0]) &&
                    view.Units.All(u => u.Seat == seat && u.Health == u.Maximum && u.Health > 0) &&
                    view.Units.Count(u => u.Kind == Hull.Worker) == view.Config.StartingWorkers &&
                    view.Remaining[home] > 0 && view.Remaining[rival] == -1,
                    $"Ridge seat {seat} invalid default HQ, roster or private ore view");
                Require(d.Apply(seat, Ready), "Default HQ failed to commit");
            }
            // A Far Shore worker can return with a load before its shop
            // is online. No credit is due until the player commissions it.
            int hand = Own(d, 1, Hull.Worker).Id;
            Order(d, 1, Maneuver.Gather, hand, RidgeLayout.HomeNode(d.View(1).HomePad));
            Until(d, Rate * 60, () => Actor(d, 1, hand).Cargo == d.Config.Load(false) &&
                AtFace(Own(d, 1, Hull.Base), (Actor(d, 1, hand).X, Actor(d, 1, hand).Y)),
                "Loaded worker never arrived at the cold shop");
            d.Step();
            Require(d.View(1).Stock == d.Config.StartAlloy && d.View(1).Delivered == 0 &&
                Actor(d, 1, hand).Cargo == d.Config.Load(false), "Cold shop credited a load");
            Order(d, 1, Maneuver.Found, 0, (int)WorksAction.Commission);
            Order(d, 0, Maneuver.Gather, Own(d, 0, Hull.Worker).Id, RidgeLayout.HomeNode(d.View(0).HomePad));
            foreach (int seat in new[] { 1, 0 })
            {
                Until(d, Rate * 60, () => d.View(seat).Delivered > 0, $"Default HQ {seat} received no alloy");
                var paid = d.View(seat);
                Require(paid.Stock == d.Config.StartAlloy + d.Config.Load(false) &&
                    paid.Delivered == d.Config.Load(false), $"Wrong first credit at HQ {seat}");
            }
            Console.WriteLine("PASS Ridge default home survey, private openings and both first deliveries");
        }

        private static void RidgeOpening()
        {
            var d = Scenario.Open(Arena.Ridge, Side.Custodians, Side.FarShore);
            var v = d.View(0);
            var lead = Own(d, 0, Hull.Lead);
            var hq = Own(d, 0, Hull.Base);
            var enemy = Own(d, 1, Hull.Base);
            var plan = RidgeHomestead.Survey(v, hq.X, hq.Y);
            int home = RidgeLayout.HomeNode(v.HomePad);
            var ore = v.Layout.Site(home);
            var deck = (X:v.Layout.SpanX(0),Y:v.Layout.SpanY(0));
            var channel = (X:v.Layout.SpanX(2),Y:v.Layout.SpanY(2));
            Require(v.Layout.Open(0) && !v.Layout.Blocked(deck.X,deck.Y) &&
                !v.Layout.Open(2) && v.Layout.Blocked(channel.X,channel.Y),
                "Opening needs a usable crossing and an unbuilt channel");
            var west = v.Layout.Cover(0, 0);
            var east = v.Layout.Cover(1, 0);
            Require(v.Own == Side.Custodians && v.FactionOf(1-v.Seat) == Side.FarShore &&
                plan.Allowed && At(lead, plan.Crew[0]) && At(hq, v.Layout.Pad(v.HomePad)) &&
                v.Units.All(u => u.Seat == 0 && u.Health == u.Maximum && u.Health > 0) &&
                v.Units.Count(u => u.Kind == Hull.Worker) == v.Config.StartingWorkers &&
                v.Remaining.Length == v.Layout.SiteTotal && v.Remaining[RidgeLayout.HomeNode(d.View(1).HomePad)] == -1,
                "Ridge starting contact, health or economy leak");
            v.Units[0].Health = 0;
            v.Remaining[home] = 0;
            Require(d.View(0).Units.All(u => u.Health > 0) && d.View(0).Remaining[home] > 0,
                "A seat view mutated Ridge");
            Require(!d.Apply(-1, Ready) && !d.Apply(2, Ready) && d.Apply(0, Ready) &&
                !d.Apply(0, Ready) && !Go(d, 0, lead.Id, deck.X, deck.Y), "Ridge early order");
            Advance(d, 60);
            Require(d.Tick == 0 && d.Apply(1, Ready), "Ridge started without both players");
            Require(!Go(d, 1, lead.Id, deck.X, deck.Y) && !Go(d, 0, hq.Id, deck.X, deck.Y) &&
                !Go(d, 0, lead.Id, int.MaxValue, 0) && !Go(d, 0, lead.Id, channel.X, channel.Y) &&
                !Go(d, 0, lead.Id, west.X, west.Y) && !Go(d, 0, lead.Id, east.X, east.Y) &&
                !Go(d, 0, lead.Id, ore.X, ore.Y) && !Go(d, 0, lead.Id, hq.X, hq.Y) &&
                !d.Apply(0, new Directive(Maneuver.Attack, lead.Id, enemy.Id)) &&
                !d.Apply(0, new Directive(Maneuver.Attack, lead.Id, hq.Id)) &&
                !d.Apply(0, new Directive(Maneuver.Gather, lead.Id, home)) &&
                !d.Apply(0, new Directive(Maneuver.Train, hq.Id, (int)Hull.Worker + 256)),
                "Ridge accepted an unauthorized, blocked, hidden or malformed order");

            Advance(d, 2701);
            Require(d.Winner < 0 && d.Tick == 2701 && v.Stock > 60 && d.View(0).Stock == v.Stock,
                "Ridge retained the relay threshold, deadline or passive income");
            Advance(d, Rate * 60 * 60 - 2701);
            Require(d.Tick == 108000 && d.Winner < 0 && d.View(1).Stock == v.Stock &&
                d.View(0).Stock == v.Stock && d.View(0).Rare == v.Rare, "Idle hour changed the match");
            March(d, 0, lead.Id, deck);
            Until(d, OrderedTravelTicks(d, 0, lead.Id, deck) + 4800, () => At(Actor(d, 0, lead.Id), deck),
                "Lead failed to reach south deck");
            Advance(d, Rate * 65);
            Require(d.Winner < 0 && d.View(0).Stock == v.Stock && d.View(0).Rare == v.Rare,
                "Standing at the old centre relay generated income or a result");
            Order(d, 1, Maneuver.Concede, 0);
            int end = d.Tick;
            d.Step();
            Require(d.Winner == 0 && d.Tick == end && !d.Apply(0, new Directive(Maneuver.Concede)),
                "Surrender failed to lock outcome");
            Console.WriteLine("PASS Ridge readiness, private views, idle hour, held centre and surrender");
        }

        private static void RidgeAdmin()
        {
            var defaults = RidgeConfig.Standard;
            var setup = Preset((0, 300), (1, 20), (2, 50), (3, 150), (4, 50),
                (5, 50), (6, 150), (7, 200), (8, 150), (9, 200));
            string encoded = setup.Encode();
            Require(RidgeConfig.TryParse(encoded, out var decoded) && decoded.Encode() == encoded &&
                !RidgeConfig.TryParse("", out _) && !RidgeConfig.TryParse(encoded + "junk", out _) &&
                !RidgeConfig.TryParse(encoded.Substring(1), out _) &&
                !RidgeConfig.TryCreate(Array.Empty<int>(), out _), "Ridge config round trip or validation");
            var raw = setup.ToArray();
            raw[0] = int.MaxValue;
            Require(!RidgeConfig.TryCreate(raw, out _) && setup[0] == 300 && defaults[0] != setup[0],
                "Ridge config escaped through a mutable buffer");
            for (int i = 0; i < RidgeConfig.Count; i++)
            {
                var rule = RidgeConfig.Setting(i);
                Require(!setup.TrySet(i, rule.Min - 1, out _) && !setup.TrySet(i, rule.Max + 1, out _),
                    $"Ridge config accepted a value outside setting {i}");
            }

            var pvp = DeployedMatch(decoded);
            pvp.Step();
            var pause = new Directive(Maneuver.Pause, 1);
            var step = new Directive(Maneuver.Step);
            var edit = new Directive(Maneuver.Tune, 8, 150, 0);
            foreach (int seat in new[] { 0, 1 })
            {
                var v = pvp.View(seat);
                Require(!v.Solo && v.Config.Encode() == encoded && v.Stock == 300 && v.Rare == 20 &&
                    !pvp.Apply(seat, pause) && !pvp.Apply(seat, step) &&
                    !pvp.Apply(seat, new Directive(Maneuver.Tune, 7, 50, 0)), "PvP admin privilege");
            }
            var scout = Own(pvp, 0, Hull.Patrol);
            Require(scout.Maximum == RidgeStats.Hits(Hull.Patrol) * 3 / 2, "Configured HP not applied");
            March(pvp, 0, scout.Id, (scout.X + 1000, scout.Y));
            pvp.Step();
            Require(Actor(pvp, 0, scout.Id).X == scout.X + 2 * RidgeStats.Speed(Hull.Patrol) / Rate,
                "Configured march speed not applied");
            var solo = DeployedMatch(solo: true);
            solo.Step();
            Require(!solo.Apply(1, pause) && !solo.Apply(1, edit) && !solo.Apply(0, step) &&
                solo.Apply(0, pause), "Solo pause authority or live edit guard");
            int tick = solo.Tick;
            Advance(solo, 3);
            Require(solo.Tick == tick && solo.View(0).Paused && !solo.Apply(1, step) &&
                !solo.Apply(1, edit) && !solo.Apply(0, new Directive(Maneuver.Tune, 0, 300, 0)) &&
                !solo.Apply(0, new Directive(Maneuver.Tune, 8, int.MaxValue, 0)) &&
                solo.Apply(0, edit) && !solo.Apply(0, new Directive(Maneuver.Tune, 8, 100, 0)),
                "Paused match advanced, accepted unauthorized input or lost revision lock");
            Require(solo.Apply(0, step), "Solo step rejected");
            Advance(solo, 3);
            var revised = solo.View(1);
            Require(solo.Tick == tick + 1 && revised.Paused && revised.ConfigRevision == 1 &&
                revised.Config[8] == 150 && revised.Units.All(u => u.Health == u.Maximum) &&
                Own(solo, 1, Hull.Base).Maximum == RidgeStats.Hits(Hull.Base) * 3 / 2 &&
                pvp.View(0).Config.Encode() == encoded && DeployedMatch().View(0).Config.Encode() == defaults.Encode(),
                "Solo edit did not propagate exactly once or changed another session");
            Order(solo, 0, Maneuver.Pause, 0);
            solo.Step();
            Require(solo.Tick == tick + 2 && !solo.View(0).Paused, "Solo did not resume");
            Console.WriteLine("PASS Ridge settings validation, round trip, isolated sessions, pause and step");
        }
    }
}
