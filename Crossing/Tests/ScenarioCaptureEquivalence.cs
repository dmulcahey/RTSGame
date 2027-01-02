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

            // Admit one retired inherited member or the complete registered
            // membership of an aggregate, by recipe and history count.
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
                bool completeGroup = direct != 0 || ids.Length > 1;
                if (completeGroup
                    ? registered.Count != ids.Length || !registered.ToHashSet(StringComparer.Ordinal).SetEquals(ids)
                    : !registered.Contains(ids[0],StringComparer.Ordinal))
                    throw new InvalidDataException($"Partial or unregistered retired membership: expected {registered.Count}, found {ids.Length}.");
                return AdmitRetiredHistories(direct,ids.Length-direct,originalHistories,restoredHistories);
            }

            // A retired inherited singleton may drop its auxiliary reference
            // games. Aggregates keep equal counts for the selected members and
            // any siblings. AdmitRetiredRecordings tracks the sibling proof owed.
            internal static bool AdmitRetiredHistories(int direct, int inherited, int original, int restored)
            {
                if (direct < 0 || inherited < 0 || (direct == 0) == (inherited == 0))
                    throw new InvalidDataException($"Unsupported retired group: {direct} direct and {inherited} inherited members.");
                int members = direct + inherited;
                bool fits = inherited == 1 ? original > 1 && restored == 1 :
                    members == 1 ? original == 1 && restored == 1 : original >= members && restored == original;
                if (!fits)
                    throw new InvalidDataException($"Wrong retired history count for {direct} direct and {inherited} inherited members: " +
                        $"found {original} original and {restored} restored.");
                return inherited == 0;
            }

            // Equal-count groups owe content and replay proof for every
            // history left after their selected member histories are claimed.
            internal static (bool Direct,int Siblings) AdmitRetiredRecordings(string[] ids,
                IReadOnlyCollection<string> registered, int original, int restored)
            {
                if (ids.Length == 1 && original == restored && original > 1 &&
                    RetiredDirectTimeline(ResolveRecipe(ids[0])))
                    return (AdmitRetiredMembers(ids,registered,1,1),original-1);
                bool direct = AdmitRetiredMembers(ids,registered,original,restored);
                return (direct,original == restored ? original-ids.Length : 0);
            }

            // Match every unclaimed history by the SHA-256 digest of its complete
            // encoding: versions, origin, seed, intervals, inputs, marks, states
            // and private window. File names and order play no part. Identical
            // siblings must occur equally often. Replay each identity once.
            internal static int VerifySiblings(string id, RecordedMatch[] original, RecordedMatch[] restored,
                HashSet<RecordedMatch> usedOld, HashSet<RecordedMatch> usedNew)
            {
                static string Identity(RecordedMatch history)
                {
                    using var archive = history.Compress();
                    return RecordedMatch.Hex(archive.TrailerDigest());
                }
                static Dictionary<string,RecordedMatch[]> Unclaimed(RecordedMatch[] histories, HashSet<RecordedMatch> used) =>
                    histories.Where(history => !used.Contains(history)).GroupBy(Identity,StringComparer.Ordinal)
                        .ToDictionary(group => group.Key,group => group.ToArray(),StringComparer.Ordinal);
                var before = Unclaimed(original,usedOld);
                var after = Unclaimed(restored,usedNew);
                int unmatched = before.Keys.Union(after.Keys,StringComparer.Ordinal).Count(key =>
                    !before.TryGetValue(key,out var left) || !after.TryGetValue(key,out var right) || left.Length != right.Length);
                if (unmatched != 0)
                    throw new InvalidDataException($"Unmatched sibling histories beside {id}: {unmatched} identities differ in content or multiplicity.");
                foreach (var rows in before.Values) rows[0].Verify();
                return before.Values.Sum(rows => rows.Length);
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

            // The unconverted siblings of one retired member, read from its
            // original run. Each supplies its private deposits to one matching
            // new game. The case still issues its own commands, and
            // VerifySiblings still compares the complete results.
            internal sealed class OriginalOpenings
            {
                private readonly List<RecordedMatch> openings;

                internal OriginalOpenings(string id, RecordedMatch cut, RecordedMatch[] original)
                {
                    var siblings = original.Where(history => !ContainsCut(history,cut)).ToArray();
                    if (siblings.Length != original.Length-1)
                        throw new InvalidDataException($"Missing or ambiguous original member {id}.");
                    // A staged or later start never came from Scenario.Open.
                    openings = siblings.Where(history => !history.StagedAtStart && history.StartTick == 0).ToList();
                }

                // Every recording was validated when read. A failure here
                // means the requested rules or survey differ from it.
                private static RidgeMap? Ground(RecordedMatch history, RidgeMap survey, RidgeRoster roster, RidgeConfig rules)
                {
                    if (history.Seed != survey.SourceSeed || !ReferenceEquals(history.Scale,survey.Scale)) return null;
                    var identity = default(Duel.CheckpointIdentity);
                    try
                    {
                        history.Marks[0].Inspect(history.Scale,rules,ref identity);
                        return identity.Roster!.SameAs(roster) ? identity.Terrain!.RestoreOpening(survey.ForRoster(roster)) : null;
                    }
                    catch (InvalidDataException) { return null; }
                }

                // Match the caller's public inputs before creating any game.
                // Recordings do not identify their caller, so two equal
                // openings cannot be told apart and neither is used.
                internal Duel Open(Arena map, Side first, Side second, RidgeConfig? config, bool solo,
                    RidgeMap? survey, int deployments, bool freePlacement)
                {
                    if (config == null || survey == null || !ReferenceEquals(survey,survey.Survey))
                        throw new InvalidDataException("Unsupported original opening: expected an explicit public survey and rules.");
                    if ((byte)second > (byte)Side.FarShore)
                        throw new ArgumentOutOfRangeException(nameof(second));
                    var roster = RidgeRoster.Pair(first,RidgeSeats.OtherFaction(first),solo);
                    var rows = openings.Select(history => (History:history,Terrain:Ground(history,survey,roster,config)))
                        .Where(row => row.Terrain != null).ToArray();
                    if (rows.Length != 1)
                        throw new InvalidDataException($"Missing, ambiguous or reused original opening: {rows.Length} recordings match.");
                    var (original,terrain) = rows[0];
                    openings.Remove(original);
                    // Inspection exposes neither the placement mode nor the
                    // requested draw, only the assigned one. The fingerprint
                    // rejects a different result of either.
                    var game = new Duel(map,first,second,config,solo,terrain,deployments,freePlacement);
                    if (!MatchRecording.Fingerprint(game).SequenceEqual(original.Marks[0].Hash))
                        throw new InvalidDataException("Changed original opening state.");
                    return game;
                }
            }

            // Set by the qualification worker for its sealed original run.
            // The launcher removes inherited CROSSING_ settings.
            internal const string OriginalOpeningDirectory = "CROSSING_ORIGINAL_OPENINGS";

            // Read fresh for each case. Its Scenario owns the result.
            internal static OriginalOpenings? LoadOriginals(string suite, string family)
            {
                if (Environment.GetEnvironmentVariable(OriginalOpeningDirectory) is not string directory) return null;
                var ids = CatalogueMembers(suite + "." + family);
                if (ids.Count != 1 || !RetiredDirectTimeline(ResolveRecipe(ids.Single()))) return null;
                if (!OwnsRecordingRoot(Home))
                    throw new InvalidDataException("Original openings require a case-owned qualification run.");
                string id = ids.Single();
                var cut = RecordedMatch.Read(Read(Path.Combine("Tests","Fixtures","Situations",id,"original.rcm"),
                    RecordedMatch.FileLimit));
                return new OriginalOpenings(id,cut,ReadCompleted(directory));
            }

            private static RecordedMatch[] ReadCompleted(string directory)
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

            // The launcher has already executed the exact owner once in each
            // mode and retained its actual result. Verify every selected member,
            // then prove the siblings owed by the retired group's accounting.
            internal static void CompareCapturedMembers(string key, string originalDirectory,
                string restoredDirectory, string originalCuts, string[] ids, string? relocation = null)
            {
                var original = ReadCompleted(originalDirectory);
                var restored = ReadCompleted(restoredDirectory);
                var (direct,siblings) = relocation==null ? (false,0) :
                    AdmitRetiredRecordings(ids,CatalogueMembers(key),original.Length,restored.Length);
                if (original.Length != restored.Length)
                {
                    if (!ids.All(UsesInheritedCapture))
                        throw new InvalidDataException("Unexpected unrelated captured history count change.");
                    Console.WriteLine($"CAPTURE_REFERENCE_COUNTS {key} original={original.Length} restored={restored.Length}");
                }
                var usedOld = new HashSet<RecordedMatch>();
                var usedNew = new HashSet<RecordedMatch>();
                var equivalent = new List<string>(ids.Length);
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
                    equivalent.Add($"CAPTURE_EQUIVALENT {key}/{id} tick={oldRow.EndTick} operation={oldRow.InputCount} extraCutFingerprints={extra}");
                }
                if (siblings != 0)
                {
                    int matched = VerifySiblings(key,original,restored,usedOld,usedNew);
                    if (matched != siblings)
                        throw new InvalidDataException($"Expected {siblings} sibling histories in {key}, matched {matched}.");
                    Console.WriteLine($"CAPTURE_SIBLINGS {key} matched={matched}");
                }
                foreach (string result in equivalent) Console.WriteLine(result);
            }
        }
    }
}
