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
            var source = ScenarioRules.Capture(RidgeConfig.Standard, seed, 0, tick, solo: true);
            if (source.EndTick != tick || source.Staged || source.SnapshotEvery != 60 || source.FingerprintEvery != 15)
                throw new InvalidDataException("Expected the synthetic three-tick Solo recording with 60/15 capture cadence.");

            var replay = new RidgeWatch(source);
            replay.Seek(tick, source.InputCount);
            DuelView view = replay.Display(seat);
            if (!view.Solo || view.Seat != seat ||
                view.Units.Single(c => c.Seat == seat && c.Kind == Hull.Base).Id != headquarters)
                throw new InvalidDataException("Wrong synthetic Solo headquarters or audience.");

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
