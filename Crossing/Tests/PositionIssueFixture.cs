#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Crossing
{
    // Recreate the intentional checkout fixture through the same filtered view,
    // cursor, library writer and scenario export used by a replay capture.
    internal static class PositionIssueFixture
    {
        internal static string Write(string output)
        {
            if (!Path.IsPathFullyQualified(output) || Path.GetFullPath(output) != output ||
                Directory.Exists(output) || File.Exists(output))
                throw new ArgumentException("Choose a fresh absolute synthetic capture root.");
            const int seed = 68231, tick = 3, seat = 0, headquarters = 3;
            // Reopen the same private geology before asking production to assign the homes.
            var rules = RidgeConfig.Standard;
            var survey = Scenario.Situation.DepositSurvey(RidgeMap.Generate(seed, coverCount: rules.CoverCount),
                "position-issue-authority", nameof(PositionIssueFixture));
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, rules, true, survey, 0);
            var source = ScenarioRules.Capture(game, tick);
            if (source.EndTick != tick || source.Staged || source.SnapshotEvery != 60 || source.FingerprintEvery != 15)
                throw new InvalidDataException("Expected the synthetic three-tick Solo recording with 60/15 capture cadence.");

            var replay = new RidgeWatch(source);
            replay.Seek(tick, source.InputCount);
            DuelView view = replay.Display(seat);
            var home = view.Units.Single(c => c.Seat == seat && c.Kind == Hull.Base);
            if (!view.Solo || view.Seat != seat || home.Id != headquarters ||
                (home.X, home.Y, replay.Applied) != (-1285000, -651000, 14))
                throw new InvalidDataException($"Wrong synthetic Solo headquarters, audience or cursor at draw {game.StartDraw}, " +
                    $"position ({home.X}, {home.Y}), {replay.Applied} orders.");

            var note = new MatchIssue(view, seat, new[] { headquarters }, headquarters, IssueTest.Actor, replay.RecordingApplied)
                { description = "Synthetic checkout position issue" };
            var library = new MatchLibrary(Path.Combine(output, "matches"));
            string id = replay.CaptureIssue(library, seat, tick, replay.Applied).GetAwaiter().GetResult()
                ?? throw new InvalidDataException("The exact synthetic replay cursor refused capture.");
            string? stale = replay.CaptureIssue(library, seat, tick, replay.Applied - 1).GetAwaiter().GetResult();
            if (stale != null)
                throw new InvalidDataException("The replay capture accepted a stale input cursor.");
            library.FinishIssue(id, note, item => JsonSerializer.Serialize(item,
                new JsonSerializerOptions { IncludeFields = true, IgnoreReadOnlyProperties = true }));

            string folder = Path.Combine(output, MatchLibrary.IssueFolder, id);
            var archived = RecordedMatch.Decode(File.ReadAllBytes(Path.Combine(folder, "match.rcm")));
            archived.Verify();
            string steps = File.ReadAllText(Path.Combine(folder, "steps.json"));
            if (archived.EndTick != tick || archived.InputCount != source.InputCount ||
                archived.FinalFingerprint != source.FinalFingerprint || note.inspected != headquarters ||
                !note.selected.SequenceEqual(new[] { headquarters }) ||
                !note.commands.Any(command => command.action == "Commit" && command.unit == 1 && command.accepted) ||
                ScenarioScript.Assertions(steps) != 7)
                throw new InvalidDataException("The synthetic capture lost its cursor, command, subject or expected predicates.");
            ScenarioScript.Run(steps, archived).Verify();
            return folder;
        }
    }
}
