#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Crossing.LegalReplay;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void LegalExploration()
        {
            var trials = new List<Trial>();
            OpeningSearch(trials);
            BridgeSearch(trials);
            FerrySearch(trials);
            var paused = trials[0].Match;
            Require(Reissue(paused, paused.Inputs.Where(i => i.Order.Action != Maneuver.Pause)) == null,
                "Dropped the pause that authorizes a step");
            var repeated = Reissue(paused, paused.Inputs);
            Require(repeated?.FinalFingerprint == paused.FinalFingerprint, "Reissue changed a legal command sequence");
            var script = ScriptFor(paused,
                new { worker = new { id = paused.Input(0).Order.Unit, seat = 0 } },
                new Dictionary<string, object> { ["worker.visible"] = true, ["view.Tick"] = paused.EndTick,
                    ["view.KeepAlloy"] = paused.Input(1).Order.X });
            var scripted = ScenarioScript.Run(ScenarioFiles.Json(script), paused);
            Require(scripted.Inputs.SequenceEqual(paused.Inputs) && scripted.FinalFingerprint == paused.FinalFingerprint,
                "Scenario conversion changed paused or same-tick commands");
            var issues = Investigate(trials);
            Require(issues.Length == 0, $"Legal exploration found {issues.Length} groups: " +
                string.Join(", ", issues.Select(c => c.Folder)));
            Console.WriteLine($"PASS {trials.Count} branches ({trials.Count(t => t.Match.Staged)} staged), seeds {string.Join(',', trials.Select(t => t.Seed))}, " +
                $"{trials.Sum(t => t.Match.InputCount)} accepted orders, pause/restore, combat, collapse, passengers");
            ReductionControls();
            ExploreVariants(trials);
        }

        // Fork only after all fixture placement. Every generated choice must
        // pass Duel.Apply, replay and reach exactly the promised clock.
        private static void Search(List<Trial> trials, Duel fixture, int seed,
            Action<Duel, Random> play, Func<RecordedMatch, Finding?> check)
        {
            var opening = fixture.Recording!.Capture();
            var game = opening.Fork(fixture.Tick);
            using var capture = Scenario.Record(game, 32, 8);
            try { play(game, new Random(seed)); }
            catch (Exception error)
            {
                error.Data["Match"] = game;
                error.Data["Actual"] = new { seed, error.Message, game.Tick, capture.InputCount };
                throw;
            }
            var match = RecordedMatch.Read(capture.Capture().Encode());
            Require(match.Staged == opening.Staged && Eligible(match),
                $"Exploration budget or provenance, seed {seed}");
            trials.Add(new Trial(seed, match, check));
        }

        private static void PauseAndLoad(Duel game, Random choices)
        {
            int tick = game.Tick;
            for (int i = choices.Next(1, 4); i > 0; --i)
            {
                Order(game, 0, Maneuver.Pause, 1);
                Order(game, 0, Maneuver.Pause, 0);
            }
            Order(game, 0, Maneuver.Pause, 1);
            Order(game, 0, Maneuver.Step, 0);
            var saved = RecordedMatch.Read(game.Recording!.Capture().Encode());
            var loaded = saved.Fork(tick, saved.InputCount);
            Require(loaded.Paused && loaded.SaveState().SequenceEqual(game.SaveState()), "Lost paused input cursor");
            loaded.Step();
            game.Step();
            Require(loaded.Tick == tick + 1 && game.Paused && loaded.SaveState().SequenceEqual(game.SaveState()),
                "Pending step lost or applied twice across load");
            Order(game, 0, Maneuver.Pause, 0);
        }

        private static Finding? CheckOrder(RecordedMatch match, Maneuver action, string assertion, int tick,
            int? actor, string field, object expected, object actual)
        {
            int at = Array.FindIndex(match.Inputs, i => i.Order.Action == action);
            if (at < 0 || expected.Equals(actual)) return null;
            return new Finding(new Signature(assertion, tick, RidgePhase.End,
                new ReplayDivergence.Field(actor, field, expected, actual), match.Input(at)),
                match.Position(tick, true), at);
        }

        // Keep the controller decisions in the verified opening. Search
        // player alternatives from its checkpoint without rewriting AI state.
        private static void OpeningSearch(List<Trial> trials)
        {
            var fixture = CapacityGame();
            using var opening = Scenario.Record(fixture);
            CapacityStart(fixture);
            for (int i = 0; i < Duel.Rate; i++) { fixture.Think(1); fixture.Step(); }
            var position = opening.Capture();
            Require(position.WorldScale && !position.Staged && position.Inputs.Any(i => i.Origin == InputOrigin.Decision) &&
                !Eligible(position), "Missing AI checkpoint or admitted controller edits");
            foreach (int seed in new[] { 109, 113, 127 })
                Search(trials, fixture, seed, (d, rng) =>
                {
                    var view = d.View(0);
                    var workers = view.Units.Where(u => u.Seat == 0 && u.Kind == Hull.Worker).ToArray();
                    Order(d, 0, Maneuver.Gather, workers[rng.Next(workers.Length)].Id, HomeNode(view.HomePad));
                    Order(d, 0, Maneuver.Reserve, 0, rng.Next(1, 50), 10);
                    Advance(d, rng.Next(1, 10));
                    PauseAndLoad(d, rng);
                }, history =>
                {
                    int at = Array.FindIndex(history.Inputs, i => i.Order.Action == Maneuver.Reserve);
                    return at < 0 ? null : CheckOrder(history, Maneuver.Reserve, "reserve across load", history.EndTick,
                        null, "KeepAlloy", history.Input(at).Order.X, history.Fork(history.EndTick).View(0).KeepAlloy);
                });
        }

        private static void BridgeSearch(List<Trial> trials)
        {
            var fixture = Match(RiverSettings(), true);
            int gun = fixture.SpanFixture(0, Hull.Heavy, 0, -6000);
            int shooter = fixture.SpanFixture(0, Hull.Patrol, 1, -2400);
            int target = fixture.SpanFixture(1, Hull.Patrol, 1, 2400);
            fixture.Step();
            int start = fixture.Tick;
            foreach (int seed in new[] { 73, 83, 89, 97 })
                Search(trials, fixture, seed, (d, rng) =>
                {
                    void Fire() => Order(d, 0, Maneuver.Stance, shooter, (int)FirePolicy.Free);
                    bool first = rng.Next(2) == 0;
                    if (first) Fire();
                    Order(d, 0, Maneuver.Breach, gun);
                    if (!first) Fire();
                    Advance(d, rng.Next(0, 25));
                    PauseAndLoad(d, rng);
                    Advance(d, start + 54 - d.Tick);
                    PauseAndLoad(d, rng); // the final warning tick
                }, history =>
                {
                    var volley = history.Fork(start + 1, history.Position(start + 1, true)).View(0);
                    var rival = volley.Units.SingleOrDefault(c => c.Id == target);
                    bool seen = rival != null && volley.Events.Any(e => e.Tick == volley.Tick &&
                        e.Source == shooter && e.Target == target && rival.InSighting(e));
                    var last = history.Fork(history.EndTick);
                    return CheckOrder(history, Maneuver.Stance, "combat sight", volley.Tick, shooter, "visible shot", true, seen)
                        ?? CheckOrder(history, Maneuver.Breach, "bridge collapse", last.Tick, gun, "open", false,
                            last.View(0).Layout.Open(0))
                        ?? CheckOrder(history, Maneuver.Breach, "unseen bridge", last.Tick, gun, "rival open", true,
                            last.View(1).Layout.Open(0));
                });
        }

        private static void FerrySearch(List<Trial> trials)
        {
            var chart = RidgeMap.Generate(68231).WithFrontier(true, true).WithWilds(RidgeMap.FeederVersion).WithCoast();
            var fixture = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, solo:true, survey:chart);
            Scenario.Order(fixture, 0, Ready);
            Scenario.Order(fixture, 1, Ready);
            var p = FleetShore(fixture.View(0).Layout, 0);
            int ferry = fixture.FleetActor(0, Hull.Ferry, p.At(13500));
            int worker = fixture.FleetActor(0, Hull.Worker, p.Landing, loaded:true);
            Order(fixture, 0, Maneuver.Land, ferry, p.X, p.Y);
            Until(fixture, 180, () => At(Actor(fixture, 0, ferry), p.LandingBerth) &&
                Actor(fixture, 0, ferry).State == Work.Idle, "exploration ferry");
            foreach (int seed in new[] { 101, 103, 107 })
                Search(trials, fixture, seed, (d, rng) =>
                {
                    Order(d, 0, Maneuver.Shelter, worker, ferry);
                    PauseAndLoad(d, rng);
                    Advance(d, rng.Next(5, 16));
                    Order(d, 0, Maneuver.Evacuate, ferry);
                    PauseAndLoad(d, rng);
                    Advance(d, 4 * Duel.Rate);
                }, history =>
                {
                    var exit = Array.FindIndex(history.Inputs, i => i.Order.Action == Maneuver.Evacuate);
                    if (exit < 0) return null;
                    int tick = history.Input(exit).Tick;
                    var held = history.Fork(tick, exit);
                    var last = history.Fork(history.EndTick).View(0);
                    bool privateCrew = held.View(0).Residents.Count(r => r.Id == worker && r.Host == ferry) == 1 &&
                        held.View(1).Residents.Length == 0 && held.View(1).Units.All(u => u.Id != worker);
                    return CheckOrder(history, Maneuver.Shelter, "private passenger", tick, worker, "resident", true, privateCrew)
                        ?? CheckOrder(history, Maneuver.Evacuate, "release once", last.Tick, ferry, "evacuated", 1, last.Evacuated)
                        ?? CheckOrder(history, Maneuver.Evacuate, "retained cargo", last.Tick, worker, "cargo", 7,
                            last.Units.SingleOrDefault(c => c.Id == worker)?.Cargo ?? -1);
                });
        }

        // A deliberately injected divergence exercises the same diagnosis as
        // a failing candidate. No fault, trigger or switch ships in the game.
        private static void ReductionControls()
        {
            var fixture = Match(solo:true);
            Advance(fixture, 4);
            int actor = Own(fixture, 0, Hull.Base).Id;
            int x = OriginX + 18000, y = fixture.View(0).Layout.MainY;
            var start = fixture.Recording!.Capture();
            Finding? Bad(RecordedMatch m) => Difference(m, d => d.InjectRallyOffset(actor, 7, RidgePhase.Combat));
            Finding? Fixed(RecordedMatch m) => Difference(m, _ => { });
            Trial Branch(int seed, int offset)
            {
                var game = start.Fork(start.EndTick);
                using var recording = Scenario.Record(game, 8, 4);
                Advance(game, 1);
                Order(game, 0, Maneuver.Rally, actor, x, y + offset);
                Order(game, 0, Maneuver.Reserve, 0, 20 + seed, 10);
                Advance(game, 5);
                return new Trial(seed, recording.Capture(), Bad);
            }
            var groups = Investigate(new[] { Branch(1, 0), Branch(2, 0), Branch(3, 1000) }, injected:true);
            Require(groups.Length == 2 && groups[0].Failure.Key.Field == new ReplayDivergence.Field(actor, "RallyX", x, x + 1)
                && groups[0].Failure.Key.Phase == RidgePhase.Travel && groups[0].Failure.Key.Tick == 7 &&
                groups.All(item => item.Reduced.InputCount == 1 && item.Reduced.Input(0).Order.Action == Maneuver.Rally),
                "Lost exact failure, command distinction or reduction");
            var sample = groups[0];
            var small = sample.Reduced;
            RecordedMatch? Change(int owner, int goal, int? tick = null) => Reissue(small, new[] {
                new MatchInput(tick ?? small.Input(0).Tick, owner, new Directive(Maneuver.Rally, actor, goal, y), InputOrigin.Player, true)
            });
            Require(Change(1, x) == null, "Reduction admitted another seat's order");
            // The identical order just after the faulty phase must pass
            // under both the original and corrected implementations.
            var neighbor = Change(0, x, small.EndTick) ?? throw new InvalidDataException("Legal neighbor rejected.");
            object Script(RecordedMatch match)
            {
                var rally = match.Input(0).Order;
                return ScriptFor(match, new { hub = new { id = actor, seat = 0 } },
                    new Dictionary<string, object> {
                        ["hub.HasRally"] = true, ["hub.RallyX"] = rally.X, ["hub.RallyY"] = rally.Y
                    });
            }
            void Reject(Case issue, RecordedMatch other, Func<RecordedMatch, Finding?> probe,
                Func<RecordedMatch, object>? recipe = null)
            {
                try { Promote(issue, other, probe, recipe ?? Script); }
                catch (InvalidDataException) { return; }
                throw new InvalidOperationException("Promoted a changed failure, broken fix or duplicate neighbor");
            }
            Reject(sample with { Failure = groups[1].Failure }, neighbor, Fixed);
            Reject(sample, neighbor, Bad);
            Reject(sample, small, Fixed);
            Reject(sample, Change(0, x + 1000)!, Fixed);
            // A tick-early rally can reach identical bytes. It is still the
            // wrong regression, even when all three predicates pass.
            var early = Reissue(small, new[] { new MatchInput(small.StartTick, 0, small.Input(0).Order,
                InputOrigin.Player, true) })!;
            Require(early.FinalFingerprint == small.FinalFingerprint, "Missing convergent control");
            Reject(sample, neighbor, Fixed, _ => Script(early));
            Promote(sample, neighbor, Fixed, Script);
            Console.WriteLine($"PASS injected fault: three branches, two causes, {sample.Source.Match.InputCount} to " +
                $"{small.InputCount} orders. Matched failure, fixed replay and neighboring regression in {sample.Folder}");
        }
    }
}
