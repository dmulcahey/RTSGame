#nullable enable
using System;
using System.IO;
using System.Collections.Generic;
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
                var (cut, saved) = ReadCapturedCut(id, originalPreparation, restoredPreparation);
                var original = RecordedMatch.Read(Read(originalHistory, RecordedMatch.FileLimit));
                var restored = RecordedMatch.Read(Read(restoredHistory, RecordedMatch.FileLimit));
                if (original.EndTick != failureTick || restored.EndTick != failureTick ||
                    original.InputCount != failureInput || restored.InputCount != failureInput ||
                    original.FinalFingerprint != terminalFingerprint ||
                    original.FingerprintCount != originalFingerprints || restored.FingerprintCount != restoredFingerprints)
                    throw new InvalidDataException("Changed actual failure endpoint.");
                int extra = CompareCapturedHistory(id,cut,saved,original,restored);
                foreach (var history in new[] { original, restored })
                {
                    var mark = history.Marks.Last(m => m.HasState);
                    if (mark.Tick != checkpointTick || mark.Applied != checkpointInput ||
                        !checkpoint.SequenceEqual(history.Window(mark.Tick, mark.Tick, mark.Applied, mark.Applied).Encode()))
                        throw new InvalidDataException("Changed retained failure checkpoint.");
                }
                return extra;
            }

            private static (RecordedMatch Cut,Duel Saved) ReadCapturedCut(string id, string originalPreparation,
                string restoredPreparation)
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

                return (cut,saved.Game);
            }

            private static bool SameInput(MatchInput a, MatchInput b) =>
                a.Tick == b.Tick && a.Seat == b.Seat && a.Origin == b.Origin &&
                a.Accepted == b.Accepted && a.Order.Same(b.Order) &&
                (a.Data == null ? b.Data == null : b.Data != null && a.Data.SequenceEqual(b.Data));

            private static bool SameMark(MatchMark a, MatchMark b)
            {
                if (a.Tick != b.Tick || a.Applied != b.Applied || !a.Hash.SequenceEqual(b.Hash) || a.HasState != b.HasState)
                    return false;
                var left = a.State;
                var right = b.State;
                return left == null ? right == null : right != null && left.SequenceEqual(right);
            }

            private static bool ContainsCut(RecordedMatch history, RecordedMatch cut)
            {
                if (history.StartTick != cut.StartTick || history.EndTick < cut.EndTick ||
                    history.InputCount < cut.InputCount || !SameMark(history.Marks[0],cut.Marks[0]))
                    return false;
                for (int i = 0; i < cut.InputCount; ++i)
                    if (!SameInput(history.Input(i),cut.Input(i))) return false;
                return true;
            }

            private static int CompareCapturedHistory(string id, RecordedMatch cut, Duel saved,
                RecordedMatch original, RecordedMatch restored)
            {
                if (original.StartTick != restored.StartTick || original.EndTick != restored.EndTick ||
                    original.InputCount != restored.InputCount || original.Seed != restored.Seed ||
                    original.Staged != restored.Staged || original.StagedAtStart != restored.StagedAtStart ||
                    original.StateVersion != restored.StateVersion || original.SnapshotEvery != restored.SnapshotEvery ||
                    original.FingerprintEvery != restored.FingerprintEvery ||
                    original.GuardSpeedMmPerSecond != restored.GuardSpeedMmPerSecond ||
                    original.FinalFingerprint != restored.FinalFingerprint ||
                    !ContainsCut(original,cut) || !ContainsCut(restored,cut) ||
                    cut.EndTick == original.EndTick && cut.InputCount == original.InputCount)
                    throw new InvalidDataException("Changed captured history identity or preparation boundary.");
                for (int i = 0; i < original.InputCount; ++i)
                    if (!SameInput(original.Input(i), restored.Input(i)) ||
                        i < cut.InputCount && !SameInput(original.Input(i), cut.Input(i)))
                        throw new InvalidDataException($"Changed recorded preparation or suffix operation {i}.");

                int retained = 0, extra = 0;
                foreach (var mark in restored.Marks)
                {
                    if (retained < original.Marks.Length && SameMark(original.Marks[retained], mark))
                    { ++retained; continue; }
                    if (extra != 0 || mark.HasState || mark.Tick != cut.EndTick || mark.Applied != cut.InputCount ||
                        RecordedMatch.Hex(mark.Hash) != cut.FinalFingerprint)
                        throw new InvalidDataException("Changed or unsupported extra captured fingerprint.");
                    ++extra;
                }
                if (retained != original.Marks.Length)
                    throw new InvalidDataException("Lost original captured fingerprint.");

                // ReadCapturedCut already independently replayed the exact
                // captured archive with the production reader. Each full
                // journal needs one forward traversal, not separate opening,
                // cut and terminal replays. Every intervening mark is checked.
                var oldEnd = original.Timeline.Open(original.Timeline.At(original.StartTick,0));
                var newEnd = restored.Timeline.Open(restored.Timeline.At(restored.StartTick,0));
                VerifyEquivalent(id, oldEnd.VerifiedGame, newEnd.VerifiedGame);
                oldEnd.Advance(cut.EndTick,cut.InputCount);
                newEnd.Advance(cut.EndTick,cut.InputCount);
                VerifyEquivalent(id, saved, oldEnd.VerifiedGame);
                VerifyEquivalent(id, saved, newEnd.VerifiedGame);
                oldEnd.Advance(original.EndTick,original.InputCount);
                newEnd.Advance(restored.EndTick,restored.InputCount);
                VerifyEquivalent(id, oldEnd.VerifiedGame, newEnd.VerifiedGame);
                return extra;
            }

            // The exact recipe left by DefineTimeline<T> once its original author
            // is retired: regenerated from data, with its own assertion trace.
            private static bool RetiredDirectTimeline(Recipe recipe) =>
                recipe.Shape.IsGenericType && recipe.Shape.GetGenericTypeDefinition()==typeof(TimelineInputs<>) &&
                recipe.AssertionTrace && !recipe.InheritedCapture && !recipe.CaptureTimeline &&
                recipe.CaptureOriginal==null && !recipe.MarkerCapture && recipe.MarkerLocals==null;

            // Admit one relocated, retired member, or the complete registered
            // membership of one direct aggregate, by recipe and history count.
            // Returns true for direct timelines, false for an inherited capture.
            internal static bool AdmitRetiredMembers(string[] ids, IReadOnlyCollection<string> registered,
                int originalHistories, int restoredHistories)
            {
                if (ids.Length == 0 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
                    throw new InvalidDataException("Expected distinct retired members.");
                int direct = 0;
                foreach (string id in ids)
                {
                    var recipe = ResolveRecipe(id);
                    if (RetiredDirectTimeline(recipe)) ++direct;
                    else if (!recipe.InheritedCapture || recipe.CaptureTimeline)
                        throw new InvalidDataException($"Unsupported retired recipe {id}: expected a direct traced timeline or an inherited capture.");
                }
                if (direct != 0 && !registered.ToHashSet(StringComparer.Ordinal).SetEquals(ids))
                    throw new InvalidDataException($"Partial or unregistered retired membership: expected {registered.Count}, found {ids.Length}.");
                return AdmitRetiredHistories(direct,ids.Length-direct,originalHistories,restoredHistories);
            }

            // An inherited capture drops its auxiliary reference games on
            // retirement, and only ever stands alone. A direct timeline never
            // had one, so a singleton has exactly one history in each run. A
            // direct aggregate can also run unconverted siblings. Both runs then
            // keep the same count, with at least one history for each member.
            internal static bool AdmitRetiredHistories(int direct, int inherited, int original, int restored)
            {
                if (direct < 0 || inherited < 0 || inherited != 0 && direct + inherited != 1 || direct + inherited == 0)
                    throw new InvalidDataException($"Unsupported retired group: {direct} direct and {inherited} inherited members.");
                bool fits = inherited != 0 ? original > 1 && restored == 1 :
                    direct == 1 ? original == 1 && restored == 1 : original >= direct && restored == original;
                if (!fits)
                    throw new InvalidDataException($"Wrong retired history count for {direct} direct and {inherited} inherited members: " +
                        $"found {original} original and {restored} restored.");
                return inherited == 0;
            }

            // One member owns one exact recording in each run. Neither can be
            // shared with another member or chosen from several candidates.
            internal static (RecordedMatch Original,RecordedMatch Restored) ClaimMember(string id, RecordedMatch cut,
                RecordedMatch[] original, RecordedMatch[] restored, HashSet<RecordedMatch> usedOld, HashSet<RecordedMatch> usedNew)
            {
                var oldRows = original.Where(history => ContainsCut(history,cut)).ToArray();
                var newRows = restored.Where(history => ContainsCut(history,cut)).ToArray();
                if (oldRows.Length != 1 || newRows.Length != 1 || !usedOld.Add(oldRows[0]) ||
                    !usedNew.Add(newRows[0]))
                    throw new InvalidDataException($"Missing, ambiguous or reused captured member {id}.");
                return (oldRows[0],newRows[0]);
            }

            // The launcher has already executed the exact owner once in each
            // mode and retained its actual result. This verifies selected
            // members' recordings, not the unrelated sibling's random data.
            internal static void CompareCapturedMembers(string key, string originalDirectory,
                string restoredDirectory, string originalCuts, string[] ids, string? relocation = null)
            {
                static RecordedMatch[] ReadMembers(string directory)
                {
                    var folder = new DirectoryInfo(Path.GetFullPath(directory));
                    ScenarioCase.RequireUnlinked(folder);
                    var files = folder.GetFileSystemInfos();
                    if (files.Length == 0 || files.Any(f =>
                        (f.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 ||
                        Path.GetExtension(f.Name) != ".rcm"))
                        throw new InvalidDataException("Missing or unsupported completed member evidence.");
                    return files.Select(f => RecordedMatch.Read(Read(f.FullName,RecordedMatch.FileLimit))).ToArray();
                }
                var original = ReadMembers(originalDirectory);
                var restored = ReadMembers(restoredDirectory);
                bool direct = relocation!=null &&
                    AdmitRetiredMembers(ids,CatalogueMembers(key),original.Length,restored.Length);
                if (original.Length != restored.Length)
                {
                    if (!ids.All(UsesInheritedCapture))
                        throw new InvalidDataException("Unexpected unrelated captured history count change.");
                    Console.WriteLine($"CAPTURE_REFERENCE_COUNTS {key} original={original.Length} restored={restored.Length}");
                }
                var usedOld = new HashSet<RecordedMatch>();
                var usedNew = new HashSet<RecordedMatch>();
                foreach (string id in ids)
                {
                    if (ResolveRecipe(id).MarkerCapture)
                        throw new InvalidDataException("A captured observation is not a converted assertion-bearing suffix.");
                    string path = Path.GetFullPath(Path.Combine("Tests","Fixtures","Situations",id));
                    var (cut,saved) = ReadCapturedCut(id,Path.Combine(originalCuts,id),path);
                    var (oldRow,newRow) = ClaimMember(id,cut,original,restored,usedOld,usedNew);
                    int extra = CompareCapturedHistory(id,cut,saved,oldRow,newRow);
                    string Records(string path) => Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(path))!)!;
                    VerifyPreparationAssertions(id,Records(originalDirectory),Records(restoredDirectory),relocation:relocation);
                    // A normal initial qualification proves prefix regeneration.
                    // A retired inherited route retains that exact already-proven
                    // recipe, and only the actual changed suffix is rechecked.
                    // A retired direct timeline can still regenerate its own
                    // prefix from data, so it is proved again.
                    if (relocation==null || direct) VerifySaved(path);
                    Console.WriteLine($"CAPTURE_EQUIVALENT {key}/{id} tick={oldRow.EndTick} operation={oldRow.InputCount} extraCutFingerprints={extra}");
                }
            }
        }
    }
}
