#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    // Headless probes only. A seed identifies a search path. Match.Seed
    // remains the map seed. Equal actor IDs alone never identify a failure.
    internal static class LegalReplay
    {
        internal sealed record Signature(string Assertion, int Tick, RidgePhase Phase,
            ReplayDivergence.Field Field, MatchInput Context);
        internal sealed record Finding(Signature Key, int Applied, int Related, RecordedMatch? Window = null);
        internal sealed record Trial(int Seed, RecordedMatch Match, RidgeMap Terrain, Func<RecordedMatch, Finding?> Probe);
        internal sealed record Case(Trial Source, Finding Failure, RecordedMatch Reduced, string Folder);

        internal static Finding? Difference(RecordedMatch match, Action<Duel> configure, RidgeMap? terrain = null)
        {
            var diff = ReplayDivergence.First(match, configure, terrain);
            if (diff == null) return null;
            int input = diff.RelatedInput ?? throw new InvalidDataException("No related order to reduce.");
            return new Finding(new Signature("replay", diff.Tick, diff.Phase, diff.Field, match.Input(input)),
                diff.Applied, input, diff.Window);
        }

        internal static bool Eligible(RecordedMatch source) =>
            source.InputCount is > 0 and <= 32 && source.EndTick - source.StartTick <= 180 &&
            source.Inputs.All(i => i.Accepted && i.Origin == InputOrigin.Player);

        // Reissue through the authority. Refused orders, injected fixtures,
        // controller state and held steps cannot be silently edited or skipped.
        internal static RecordedMatch? Reissue(RecordedMatch source, IEnumerable<MatchInput> orders, RidgeMap? terrain = null)
        {
            if (!Eligible(source)) return null;
            var game = source.Timeline.Open(source.Timeline.At(source.StartTick, 0), terrain).VerifiedGame;
            using var capture = game.Record(source.SnapshotEvery, source.FingerprintEvery, seed: source.Seed);
            bool Reach(int tick)
            {
                if (tick > source.EndTick) return false;
                while (game.Tick < tick)
                {
                    int before = game.Tick;
                    game.Step();
                    if (game.Tick != before + 1) return false;
                }
                return game.Tick == tick;
            }
            foreach (var item in orders)
                if (!item.Accepted || item.Origin != InputOrigin.Player || capture.InputCount >= source.InputCount || !Reach(item.Tick) ||
                    !game.Apply(item.Seat, item.Order)) return null;
            if (!Reach(source.EndTick)) return null;
            var result = capture.Capture();
            Scenario.VerifyHistory(result, null, terrain);
            return result;
        }

        private static RecordedMatch Reduce(Trial trial, Finding failure)
        {
            var best = trial.Match;
            if (trial.Probe(best)?.Key != failure.Key)
                throw new InvalidDataException("Original failure did not repeat.");
            // ReplayDivergence already trims the prefix and suffix. Its byte
            // comparison alone cannot establish the same first cause.
            if (failure.Window is RecordedMatch clip && Eligible(clip) && trial.Probe(clip)?.Key == failure.Key)
                best = clip;
            // Bounded deletion, retaining tick and order for every survivor.
            // Do not claim a global minimum or edit the opening checkpoint.
            for (int i = best.InputCount - 1; i >= 0; i--)
            {
                var cut = Reissue(best, best.Inputs.Where((_, j) => j != i), trial.Terrain);
                if (cut != null && Eligible(cut) && trial.Probe(cut)?.Key == failure.Key) best = cut;
            }
            return best;
        }

        // All members of a group keep their own authoritative recording.
        // Diagnose and minimize one example per exact assertion and input.
        internal static Case[] Investigate(IEnumerable<Trial> trials, bool injected = false)
        {
            var failures = new List<(Trial Trial, Finding Fault)>();
            foreach (var trial in trials)
            {
                if (!Eligible(trial.Match))
                    throw new InvalidDataException("Expected a bounded legal player branch.");
                Scenario.VerifyHistory(trial.Match, null, trial.Terrain);
                if (trial.Probe(trial.Match) is Finding fault) failures.Add((trial, fault));
            }
            var cases = new List<Case>();
            foreach (var group in failures.GroupBy(hit => hit.Fault.Key))
            {
                var (trial, fault) = group.First();
                string folder = NewFolder(injected ? "injected-controls" : "exploration");
                var members = group.Select((hit, i) =>
                {
                    string file = i == 0 ? "history.rcm" : $"related-{i}.rcm";
                    byte[] bytes = hit.Trial.Match.Encode();
                    Save(Path.Combine(folder, file), bytes);
                    return new { hit.Trial.Seed, hit.Fault.Applied, hit.Fault.Related, file, hash = Hash(bytes) };
                }).ToArray();
                var key = group.Key;
                var item = key.Context;
                var cmd = item.Order;
                var error = Scenario.Assertion(key.Field.ToString(), key.Assertion);
                error.Data["Actual"] = key.Field.Actual;
                var observed = trial.Match.Timeline.Open(trial.Match.Timeline.At(key.Tick, fault.Applied), trial.Terrain).VerifiedGame;
                Diagnose(folder, trial.Match, observed, key.Assertion,
                    error, "Tools/scenario.sh suite LEGAL_EXPLORE", key.Field.Expected.ToString(), announce:false);
                bool command = fault.Applied > 0 && trial.Match.Input(fault.Applied - 1).Tick == key.Tick;
                int tick = command ? key.Tick : key.Tick - 1, applied = command ? fault.Applied - 1 : fault.Applied;
                var prior = trial.Match.Window(tick, tick, trial.Terrain, applied, applied);
                Save(Path.Combine(folder, "before.rcm"), prior.Encode());
                Write(folder, "cause.json", new {
                    injected, key.Assertion, key.Tick, phase = key.Phase.ToString(), key.Field, members,
                    prior = new { tick, applied, prior.FinalFingerprint },
                    context = new { item.Seat, item.Tick, action = cmd.Action.ToString(), cmd.Unit, cmd.X, cmd.Y,
                        cmd.Heading, cmd.Flags, cmd.X2, cmd.Y2 }
                });
                var reduced = Reduce(trial, fault);
                Save(Path.Combine(folder, "reduced.rcm"), reduced.Encode());
                cases.Add(new Case(trial, fault, reduced, folder));
            }
            return cases.ToArray();
        }

        // Replay the retained stream. Only a zero-duration case or a deliberate
        // timing control needs explicit orders at the opening cursor.
        internal static object ScriptFor(RecordedMatch match, object actors, object expect, bool issueAtOpening = false)
        {
            var steps = new List<object>();
            if (match.StartTick == match.EndTick || issueAtOpening)
            {
                foreach (var input in match.Inputs)
                {
                    var cmd = input.Order;
                    steps.Add(new { order = new { action = cmd.Action.ToString(), seat = input.Seat, unit = cmd.Unit,
                        x = cmd.X, y = cmd.Y, heading = cmd.Heading, x2 = cmd.X2, y2 = cmd.Y2,
                        flags = cmd.Flags == OrderFlags.None ? Array.Empty<string>() : cmd.Flags.ToString().Split(", ") } });
                }
            }
            if (match.EndTick > match.StartTick) steps.Add(new { advance = match.EndTick - match.StartTick });
            steps.Add(new { expect });
            return new { version = ScenarioScript.Version, tick = match.StartTick, applied = 0, actors, steps };
        }

        // Promote verified branches using the existing parser and immutable
        // regression format. Never copy private histories into source control.
        internal static void Promote(Case issue, RecordedMatch neighbor, Func<RecordedMatch, Finding?> fixedProbe,
            Func<RecordedMatch, object> script)
        {
            var terrain = issue.Source.Terrain;
            var full = RecordedMatch.Read(Read(Path.Combine(issue.Folder, "history.rcm")), issue.Source.Match.Scale,
                out _, openingTerrain: terrain);
            var small = RecordedMatch.Read(Read(Path.Combine(issue.Folder, "reduced.rcm")), issue.Reduced.Scale,
                out _, openingTerrain: terrain);
            if (!full.Encode().SequenceEqual(issue.Source.Match.Encode()) ||
                !small.Encode().SequenceEqual(issue.Reduced.Encode()))
                throw new InvalidDataException("Retained failure or reduction changed.");
            if (!Eligible(neighbor) || neighbor.Staged != small.Staged || neighbor.Seed != small.Seed ||
                neighbor.EndTick != small.EndTick || neighbor.StartTick != small.StartTick ||
                !small.Marks[0].Hash.SequenceEqual(neighbor.Marks[0].Hash) ||
                neighbor.InputCount != small.InputCount || neighbor.Inputs.Zip(small.Inputs).Count(p => !p.First.Equals(p.Second)) != 1)
                throw new InvalidDataException("Expected one different legal order from the same opening.");
            Scenario.VerifyHistory(full, null, terrain);
            Scenario.VerifyHistory(small, null, terrain);
            Scenario.VerifyHistory(neighbor, null, terrain);
            if (issue.Source.Probe(full)?.Key != issue.Failure.Key || issue.Source.Probe(small)?.Key != issue.Failure.Key ||
                fixedProbe(full) != null || fixedProbe(small) != null || fixedProbe(neighbor) != null ||
                issue.Source.Probe(neighbor) != null)
                throw new InvalidDataException("Missing exact failure, fixed pass or passing neighbor.");
            object Validate(RecordedMatch source)
            {
                var recipe = script(source);
                string json = Json(recipe);
                var branch = ScenarioScript.Run(json, source);
                if (ScenarioScript.Assertions(json) < 1 || branch.StartTick != source.StartTick ||
                    branch.EndTick != source.EndTick || !branch.Marks[0].Hash.SequenceEqual(source.Marks[0].Hash) ||
                    branch.FinalFingerprint != source.FinalFingerprint || !branch.Inputs.SequenceEqual(source.Inputs))
                    throw new InvalidDataException("Promoted script changed the command stream or result.");
                return recipe;
            }
            var control = Validate(small);
            var nearby = Validate(neighbor);
            string Pin(string name, RecordedMatch source, object recipe)
            {
                string path = Path.Combine(issue.Folder, name + ".rcm");
                if (name != "reduced") Save(path, source.Encode());
                Write(issue.Folder, name + ".json", recipe);
                string bundle = ScenarioCase.Run(Path.ChangeExtension(path, ".json"), path, issue.Folder);
                return Path.GetRelativePath(issue.Folder, bundle);
            }
            Write(issue.Folder, "promotion.json", new {
                original = Hash(full.Encode()), regression = Pin("reduced", small, control), neighbor = Pin("neighbor", neighbor, nearby)
            });
        }
    }
}
