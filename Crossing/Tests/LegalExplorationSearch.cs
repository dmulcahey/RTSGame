#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Crossing.LegalReplay;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Deliberately bad restore in the checks assembly only.
        internal void InjectLostStep() => RidgeWillStep = false;
    }

    public static partial class DuelChecks
    {
        // Compare both private reports locally, including rival sighting
        // identities and the Watch cutoff. A solo opponent is not a network
        // player, so its filtered report must never enter the player decoder.
        private static byte[] ObservationBytes(DuelView view)
        {
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            DuelTransport.WriteReport(writer, 1, 1, view, view.Events.ToArray(), 0, Array.Empty<(long, RidgeOrderResult)>());
            writer.Write(view.EffectsThrough);
            return bytes.ToArray();
        }

        private static void ExploreVariants(List<Trial> trials, Trial opening)
        {
            EvolveOrders(opening);
            ExploreClock(opening);
            int pairs = 0, watches = 0;
            bool priorSight = false;
            foreach (var trial in trials)
            {
                var match = trial.Match;
                var terrain = trial.Terrain;
                Console.WriteLine($"Legal exploration: checking restore and playback variants for seed {trial.Seed}");
                // Resume both before and after the pending step is serialized.
                int index = match.Inputs.FindIndex(i => i.Order.Action == Maneuver.Step);
                Require(index >= 0, $"Missing paused operation, seed {trial.Seed}");
                int tick = match.Input(index).Tick;
                var live = OpenLegal(match, terrain, tick, index).VerifiedGame;
                // A replay checkpoint has a separate private knowledge snapshot.
                // Restore it at the same pending operation as the authoritative bytes.
                var pending = OpenLegal(match, terrain, tick, index + 1).VerifiedGame;
                var knowledge = pending.CaptureKnowledge();
                var loaded = Duel.RestoreState(pending.SaveState(), match.Scale, terrain);
                loaded.RestoreKnowledge(knowledge);
                for (int seat = 0; seat < pending.SeatCount; seat++)
                {
                    var expected = pending.View(seat);
                    priorSight |= expected.Units.Any(u => u.Seat != seat && u.Sighting > 0 && u.SeenFrom < tick);
                    Require(ObservationBytes(expected).SequenceEqual(ObservationBytes(loaded.View(seat))),
                        $"Private checkpoint changed before stepping, seed {trial.Seed}, seat {seat}");
                }
                Scenario.Order(live, 0, match.Input(index).Order);
                live.Step();
                loaded.Step();
                Require(live.Tick == tick + 1 && live.SaveState().SequenceEqual(loaded.SaveState()),
                    $"Pending step changed across restore, seed {trial.Seed}");

                // Different seats' private reserve settings commute. Changing
                // one must affect the owner and leave the rival packet intact.
                for (int seat = 0; seat <= 1; seat++)
                {
                    var owner = ObservationBytes(live.View(seat));
                    var other = ObservationBytes(live.View(1 - seat));
                    int amount = live.View(seat).KeepAlloy == 1 ? 2 : 1;
                    Order(live, seat, Maneuver.Reserve, 0, amount, 0);
                    Require(!owner.SequenceEqual(ObservationBytes(live.View(seat))) &&
                        other.SequenceEqual(ObservationBytes(live.View(1 - seat))), $"Private reserve, seed {trial.Seed}");
                    int reverse = 1 - seat;
                    Order(loaded, reverse, Maneuver.Reserve, 0, loaded.View(reverse).KeepAlloy == 1 ? 2 : 1, 0);
                }
                Require(live.SaveState().SequenceEqual(loaded.SaveState()) && Enumerable.Range(0, 2).All(s =>
                    ObservationBytes(live.View(s)).SequenceEqual(ObservationBytes(loaded.View(s)))), "Independent seat orders diverged");

                // Negative control. Two writes to the same owner's setting
                // must remain ordered and still be invisible to its rival.
                Order(live, 0, Maneuver.Reserve, 0, 10);
                Order(live, 0, Maneuver.Reserve, 0, 20);
                Order(loaded, 0, Maneuver.Reserve, 0, 20);
                Order(loaded, 0, Maneuver.Reserve, 0, 10);
                Require(!ObservationBytes(live.View(0)).SequenceEqual(ObservationBytes(loaded.View(0))) &&
                    ObservationBytes(live.View(1)).SequenceEqual(ObservationBytes(loaded.View(1))),
                    $"Dependent writes or private state were indistinguishable, seed {trial.Seed}");

                // Swap only two known independent operations at the same tick.
                var orders = match.Inputs.ToArray();
                if (orders.Length > 1 && orders[0].Tick == orders[1].Tick && (orders[0].Order.Action, orders[1].Order.Action) is
                    (Maneuver.Gather, Maneuver.Reserve) or (Maneuver.Stance, Maneuver.Breach) or (Maneuver.Breach, Maneuver.Stance))
                {
                    (orders[0], orders[1]) = (orders[1], orders[0]);
                    var swapped = Reissue(match, orders, terrain) ??
                        throw new InvalidOperationException($"Independent same-tick order refused, seed {trial.Seed}");
                    var originalEnd = OpenLegal(match, terrain, match.EndTick).VerifiedGame;
                    var swappedEnd = OpenLegal(swapped, terrain, match.EndTick).VerifiedGame;
                    Require(swapped.FinalFingerprint == match.FinalFingerprint && Enumerable.Range(0, 2).All(s =>
                        ObservationBytes(swappedEnd.View(s)).SequenceEqual(ObservationBytes(originalEnd.View(s)))),
                        $"Independent same-tick order permutation, seed {trial.Seed}");
                    pairs++;
                }
                if (match.Staged) continue; // Player playback forbids fixtures.
                // Both cadences of the first played match restore without shared ground.
                var watchGround = watches == 0 ? null : terrain;
                using var normalSource = new MatchChainPlayback(match, watchGround);
                using var fastSource = new MatchChainPlayback(match, watchGround);
                var normal = new RidgeWatch(normalSource);
                var fast = new RidgeWatch(fastSource) { SpeedTenths = RidgeWatch.Maximum, PlaybackPaused = false };
                for (int i = match.StartTick; i < match.EndTick; i++) normal.SingleStep();
                fast.Advance(long.MaxValue);
                Require(normal.Finished && fast.Finished && Enumerable.Range(0, 2).All(s =>
                    ObservationBytes(normal.Display(s)).SequenceEqual(ObservationBytes(fast.Display(s)))),
                    $"Watch cadence changed filtered reports, seed {trial.Seed}");
                watches++;
            }
            Require(priorSight, "No checkpoint carried a sighting across ticks");
            Require(pairs > 0 && watches > 0, "Lost order or playback comparison");
            Console.WriteLine($"PASS {trials.Count} restore and hidden seat variants, {pairs} permutations, {watches} Watch pairs");
        }

        // Count observed actor transitions, never elapsed time, random
        // coordinates or differences between raw recording bytes.
        private static int WorkerTransitions(RecordedMatch match, RidgeMap terrain)
        {
            var cursor = OpenLegal(match, terrain, match.StartTick, 0);
            var seen = new HashSet<(int Id, Work Before, Work After)>();
            for (int i = 0; i < match.InputCount; i++)
            {
                var input = match.Input(i);
                if (input.Order.Action is not (Maneuver.Gather or Maneuver.Stop)) continue;
                cursor.Advance(input.Tick, i);
                var before = Actor(cursor.Game, 0, input.Order.Unit).State;
                cursor.Advance(input.Tick, i + 1);
                var after = Actor(cursor.Game, 0, input.Order.Unit).State;
                if (before != after) seen.Add((input.Order.Unit, before, after));
            }
            return seen.Count;
        }

        private static void EvolveOrders(Trial opening)
        {
            const int seed = 81253, generations = 3, children = 4;
            var rng = new Random(seed);
            var best = opening.Match;
            var terrain = opening.Terrain;
            var workers = OpenLegal(best, terrain, best.StartTick, 0).VerifiedGame.View(0).Units
                .Where(u => u.Seat == 0 && u.Kind == Hull.Worker).Select(u => u.Id).Order().ToArray();
            int node = best.Input(0).Order.X;
            // Mutate redundant pause/resume pairs, preserving the final
            // pause, pending step and resume that the original case exercises.
            int first = best.Inputs.FindIndex(i => i.Order.Action == Maneuver.Pause);
            int pairs = (best.Inputs.FindIndex(i => i.Order.Action == Maneuver.Step) - 1 - first) / 2;
            Require(first >= 0 && pairs > 0 && workers.Length >= 2 && best.Input(0).Order.Action == Maneuver.Gather,
                "Missing evolutionary starting position");
            int baseline = WorkerTransitions(best, terrain), score = baseline;
            var candidates = new List<Trial>();
            var scores = new int[generations];
            for (int generation = 0; generation < generations; generation++)
            {
                var parent = best;
                for (int child = 0; child < children; child++)
                {
                    var inputs = parent.Inputs.ToArray();
                    int at = first + 2 * rng.Next(pairs);
                    for (int j = at; j < at + 2; j++)
                    {
                        int worker = workers[rng.Next(workers.Length)];
                        var command = rng.Next(2) == 0 ? new Directive(Maneuver.Stop, worker) :
                            new Directive(Maneuver.Gather, worker, node);
                        inputs[j] = new MatchInput(inputs[j].Tick, 0, command, InputOrigin.Player, true);
                    }
                    var attempt = Reissue(parent, inputs, terrain);
                    if (attempt == null) continue;
                    candidates.Add(new Trial(seed, attempt, terrain, opening.Probe));
                    int fitness = WorkerTransitions(attempt, terrain);
                    if (fitness > score) { best = attempt; score = fitness; }
                }
                scores[generation] = score;
            }
            var faults = Investigate(candidates);
            Require(faults.Length == 0, "Evolved failures: " + string.Join(", ", faults.Select(f => f.Folder)));
            Require(score > baseline, "No new legal worker transitions");
            string folder = ScenarioFiles.NewFolder("evolution");
            string path = Path.Combine(folder, "strongest.rcm");
            byte[] retained = best.Encode();
            ScenarioFiles.Save(path, retained);
            var winner = RecordedMatch.Read(ScenarioFiles.Read(path));
            winner.Verify();
            Require(WorkerTransitions(winner, terrain) == score && winner.FinalFingerprint == best.FinalFingerprint &&
                winner.Inputs.SequenceEqual(best.Inputs) && opening.Probe(winner) == null, "Evolved replay changed");
            ScenarioFiles.Write(folder, "selection.json", new { seed, generations, children, origin = opening.Seed,
                accepted = candidates.Count, baseline, scores, score, winner.FinalFingerprint, hash = ScenarioFiles.Hash(retained) });
            Console.WriteLine($"PASS seed {seed}, {generations} generations, {candidates.Count} legal children, " +
                $"{baseline} to {score} distinct worker transitions, {path}");
        }

        // Enumerate same-tick clock operations, then exercise one update
        // wherever authorized. Only exact checkpoint bytes merge nodes.
        private static void ExploreClock(Trial trial)
        {
            const int depth = 3;
            var actions = new[] { new Directive(Maneuver.Pause, 1), new Directive(Maneuver.Pause),
                new Directive(Maneuver.Step), new Directive(Maneuver.Reserve, 0, 20, 10) };
            var opening = trial.Match;
            var terrain = trial.Terrain;
            int start = opening.StartTick;
            var root = OpenLegal(opening, terrain, start, 0).VerifiedGame;
            var visited = new HashSet<string>(StringComparer.Ordinal) { Convert.ToBase64String(root.SaveState()) };
            var queue = new Queue<Directive[]>();
            queue.Enqueue(Array.Empty<Directive>());
            Finding? Probe(RecordedMatch match, bool drop)
            {
                var game = OpenLegal(match, terrain, start, match.InputCount).VerifiedGame;
                var restored = Duel.RestoreState(game.SaveState(), match.Scale, terrain);
                if (drop) restored.InjectLostStep();
                restored.Step();
                if (restored.Tick == match.EndTick) return null;
                int related = match.Inputs.FindIndex(i => i.Order.Action == Maneuver.Step);
                Require(related >= 0, "Clock changed on a branch without a pending step");
                return new Finding(new Signature("pending step", match.EndTick, RidgePhase.Clock,
                    new ReplayDivergence.Field(null, "Tick", match.EndTick, restored.Tick), match.Input(related)),
                    match.InputCount, related);
            }
            int duplicates = 0, refused = 0;
            Trial? shortest = null;
            while (queue.TryDequeue(out var prefix))
            {
                foreach (var action in actions)
                {
                    var game = OpenLegal(opening, terrain, start, 0).VerifiedGame;
                    using var recording = game.Record();
                    foreach (var item in prefix) Scenario.Order(game, 0, item);
                    if (!game.Apply(0, action)) { refused++; continue; }
                    byte[] state = game.SaveState();
                    if (!visited.Add(Convert.ToBase64String(state))) { duplicates++; continue; }
                    if (prefix.Length + 1 < depth) queue.Enqueue(prefix.Append(action).ToArray());
                    if (game.Paused && !game.StepPending)
                    {
                        var held = Duel.RestoreState(state, opening.Scale, terrain);
                        held.Step();
                        Require(state.SequenceEqual(held.SaveState()), "Held clock changed after restore");
                        continue;
                    }
                    game.Step();
                    var match = recording.Capture();
                    Scenario.VerifyHistory(match, null, terrain);
                    Require(Eligible(match) && Probe(match, false) == null, "Clean restore broke a clock edge");
                    if (Probe(match, true) != null)
                        shortest ??= new Trial(0, match, terrain, m => Probe(m, true));
                }
            }
            Require(duplicates > 0 && refused > 0 && shortest?.Match.InputCount == 2 &&
                shortest.Match.Input(0).Order.Action == Maneuver.Pause && shortest.Match.Input(1).Order.Action == Maneuver.Step,
                "Breadth-first search missed the shortest lost-step counterexample");
            var issue = Investigate(new[] { shortest! }, injected:true).Single();
            var commands = issue.Reduced.Inputs.ToArray();
            commands[1] = new MatchInput(start, 0, new Directive(Maneuver.Pause), InputOrigin.Player, true);
            var neighbor = Reissue(issue.Reduced, commands, terrain) ?? throw new InvalidDataException("Missing clean resume");
            int worker = Own(root, 0, Hull.Worker).Id;
            Promote(issue, neighbor, m => Probe(m, false), m => ScriptFor(m,
                new { worker = new { id = worker, seat = 0 } }, new Dictionary<string, object> {
                    ["worker.visible"] = true, ["view.Tick"] = start + 1,
                    ["view.Paused"] = m.Input(1).Order.Action == Maneuver.Step
                }));
            Console.WriteLine($"PASS clock depth {depth}, {visited.Count} states, {duplicates} duplicates, {refused} refused, " +
                $"shortest lost step Pause/Step, promoted with Pause/Resume in {issue.Folder}");
        }
    }
}
