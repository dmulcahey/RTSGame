#nullable enable
using System;
using System.IO;
using System.Linq;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    internal sealed partial class Scenario
    {
        internal sealed partial class Situation
        {
            // This is conversion evidence, not a test pass. A saved
            // continuation can retain one additional fingerprint at its cut.
            // Only that exact non-state mark may differ from the original.
            internal static int CompareRedHistories(string id, string originalHistory, string restoredHistory,
                string originalPreparation, string restoredPreparation, int failureTick, int failureInput,
                int checkpointTick, int checkpointInput, int originalFingerprints, int restoredFingerprints,
                string terminalFingerprint, byte[] checkpoint)
            {
                var folder = new DirectoryInfo(Path.GetFullPath(originalPreparation));
                ScenarioCase.RequireUnlinked(folder);
                var leaves = new[] { "expected.json", "inputs.json", "original.rcm", "source.json" };
                var files = folder.GetFileSystemInfos();
                if (files.Any(f => (f.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) ||
                    !leaves.SequenceEqual(files.Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal)))
                    throw new InvalidDataException("Incomplete original failed preparation.");
                byte[] Leaf(string name, int limit = 1 << 20) => Read(Path.Combine(folder.FullName, name), limit);
                var cutBytes = Leaf("original.rcm", RecordedMatch.FileLimit);
                var cut = RecordedMatch.Read(cutBytes);
                if (!Leaf("source.json").SequenceEqual(Source(id, cut, cutBytes, Leaf("inputs.json"), Leaf("expected.json"))))
                    throw new InvalidDataException("Changed original failed preparation companions.");
                var saved = ReadSaved(id, Path.GetFullPath(restoredPreparation), cutBytes);
                if (!saved.Bytes.SequenceEqual(cutBytes))
                    throw new InvalidDataException("Changed regenerated failed preparation.");

                var original = RecordedMatch.Read(Read(originalHistory, RecordedMatch.FileLimit));
                var restored = RecordedMatch.Read(Read(restoredHistory, RecordedMatch.FileLimit));
                if (original.StartTick != restored.StartTick || original.EndTick != failureTick ||
                    restored.EndTick != failureTick || original.InputCount != failureInput || restored.InputCount != failureInput ||
                    original.Seed != restored.Seed || original.Staged != restored.Staged ||
                    original.StagedAtStart != restored.StagedAtStart || original.StateVersion != restored.StateVersion ||
                    original.SnapshotEvery != restored.SnapshotEvery || original.FingerprintEvery != restored.FingerprintEvery ||
                    original.GuardSpeedMmPerSecond != restored.GuardSpeedMmPerSecond ||
                    original.FinalFingerprint != restored.FinalFingerprint || original.FinalFingerprint != terminalFingerprint ||
                    original.FingerprintCount != originalFingerprints || restored.FingerprintCount != restoredFingerprints ||
                    cut.StartTick != original.StartTick ||
                    cut.EndTick > failureTick || cut.InputCount > failureInput ||
                    (cut.EndTick == failureTick && cut.InputCount == failureInput))
                    throw new InvalidDataException("Changed failure history identity or preparation boundary.");

                static bool SameInput(MatchInput a, MatchInput b) =>
                    a.Tick == b.Tick && a.Seat == b.Seat && a.Origin == b.Origin &&
                    a.Accepted == b.Accepted && a.Order.Same(b.Order) &&
                    (a.Data == null ? b.Data == null : b.Data != null && a.Data.SequenceEqual(b.Data));
                for (int i = 0; i < original.InputCount; ++i)
                    if (!SameInput(original.Input(i), restored.Input(i)) ||
                        i < cut.InputCount && !SameInput(original.Input(i), cut.Input(i)))
                        throw new InvalidDataException($"Changed recorded failure operation {i}.");

                static bool SameMark(MatchMark a, MatchMark b)
                {
                    if (a.Tick != b.Tick || a.Applied != b.Applied || !a.Hash.SequenceEqual(b.Hash) || a.HasState != b.HasState)
                        return false;
                    var left = a.State;
                    var right = b.State;
                    return left == null ? right == null : right != null && left.SequenceEqual(right);
                }
                int retained = 0, extra = 0;
                foreach (var mark in restored.Marks)
                {
                    if (retained < original.Marks.Length && SameMark(original.Marks[retained], mark))
                    { ++retained; continue; }
                    if (extra != 0 || mark.HasState || mark.Tick != cut.EndTick || mark.Applied != cut.InputCount ||
                        RecordedMatch.Hex(mark.Hash) != cut.FinalFingerprint)
                        throw new InvalidDataException("Changed or unsupported extra failure fingerprint.");
                    ++extra;
                }
                if (retained != original.Marks.Length)
                    throw new InvalidDataException("Lost original failure fingerprint.");

                // Independently replay both entire journals and the original cut.
                var oldEnd = VerifyHistory(original, null);
                var newEnd = VerifyHistory(restored, null);
                var captured = VerifyHistory(cut, null);
                VerifyEquivalent(id, oldEnd.VerifiedGame, newEnd.VerifiedGame);
                VerifyEquivalent(id, captured.VerifiedGame, saved.Game);
                Duel At(RecordedMatch history, int tick, int applied) =>
                    history.Timeline.Open(history.Timeline.At(tick, applied)).VerifiedGame;
                VerifyEquivalent(id, At(original, original.StartTick, 0), At(restored, restored.StartTick, 0));
                VerifyEquivalent(id, captured.VerifiedGame, At(original, cut.EndTick, cut.InputCount));
                VerifyEquivalent(id, captured.VerifiedGame, At(restored, cut.EndTick, cut.InputCount));
                foreach (var history in new[] { original, restored })
                {
                    var mark = history.Marks.Last(m => m.HasState);
                    if (mark.Tick != checkpointTick || mark.Applied != checkpointInput ||
                        !checkpoint.SequenceEqual(history.Window(mark.Tick, mark.Tick, mark.Applied, mark.Applied).Encode()))
                        throw new InvalidDataException("Changed retained failure checkpoint.");
                }
                return extra;
            }
        }
    }
}
