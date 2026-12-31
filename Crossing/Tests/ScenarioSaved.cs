#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    internal sealed partial class Scenario
    {
        internal sealed partial class Situation
        {
            // Authoring and the expensive prefix proof are explicit operations.
            // Ordinary cases restore independent copies with the production reader.
            private sealed record Recipe(Type Shape, Func<(Duel Game, object Values)> Author,
                string Boundary, Func<Duel, object, bool> AtBoundary, bool PreserveHistory);
            private static Recipe Define<T>(Func<(Duel Game, T Values)> author,
                string boundary, Func<Duel, T, bool> atBoundary, bool history = false) where T : class =>
                new Recipe(typeof(T), () => { var pair = author(); return (pair.Game, pair.Values); },
                    boundary, (game, values) => atBoundary(game, (T)values), history);

            private static readonly Dictionary<string, Recipe> Recipes = RegisterRecipes();
            private static Dictionary<string, Recipe> RegisterRecipes()
            {
                var recipes = new Dictionary<string, Recipe>(StringComparer.Ordinal)
                {
                    ["same-bank-freight"] = Define(DuelChecks.AuthorSameBankFreight,
                        "Paid Thimble stopped with its entire load uncredited", DuelChecks.AtSameBankFreightCut),
                    ["queued-intent"] = Define(DuelChecks.AuthorQueuedIntent, "Before first March, two human reports",
                        (d, x) => d.Tick == 1 && !d.Solo && !d.Paused && x.FirstX != x.SecondX),
                    ["private-travel-geometry"] = Define(DuelChecks.AuthorPrivateTravelGeometry,
                        "Before March toward a hidden deposit", (d, x) => d.Tick == 2 && d.CheckpointTerrain.HasPrivateDeposits),
                    ["private-deposit-activation"] = Define(DuelChecks.AuthorPrivateDepositActivation,
                        "Before testing occupied activation", (d, x) => d.Tick == 2 && d.Solo && d.CheckpointTerrain.HasPrivateDeposits)
                };
                foreach (int seat in new[] { 0, 1 })
                {
                    foreach (bool compact in new[] { false, true })
                        recipes.Add($"shore-dispatch-{(compact ? "compact" : "wide")}-{seat}",
                            Define(() => DuelChecks.AuthorShoreDispatch(compact, seat), "Before the selected worker orders a shore lot",
                                (d, x) => x.Seat == seat && x.Compact == compact && x.Seed == (compact ? 615 : 68231) &&
                                    d.Tick == 1 + seat && x.Tick == d.Tick && d.AllActiveSeatsReady));
                }
                return recipes;
            }

            internal static RidgeMap Proposals(RidgeMap survey)
            {
                var rows = Enumerable.Range(0, survey.SiteTotal).Select(id =>
                {
                    var at = survey.Site(id);
                    return (Id: id, at.X, at.Y);
                }).ToArray();
                return survey.WithDeposits(rows, host:true, yields:new ushort[rows.Length]);
            }

            internal static bool Known(string id) => Recipes.ContainsKey(id);
            private static Recipe ResolveRecipe(string id) => Recipes.TryGetValue(id, out var recipe) ?
                recipe : throw new InvalidDataException($"Unknown saved situation {id}.");
            private static readonly JsonSerializerOptions Shapes = new JsonSerializerOptions
                { IncludeFields = true, WriteIndented = true };
            private static byte[] Details(Recipe recipe, object values) =>
                JsonSerializer.SerializeToUtf8Bytes(values, recipe.Shape, Shapes);
            private static byte[] Expected(Recipe recipe) => Encoding.UTF8.GetBytes(Json(new
            {
                boundary = recipe.Boundary, applied = recipe.PreserveHistory ? 3 : 0,
                inputType = recipe.Shape.Name
            }));
            private static byte[] Source(string id, RecordedMatch cut, byte[] recording, byte[] inputs, byte[] expected) =>
                Encoding.UTF8.GetBytes(Json(new
                {
                    format = 1, recipe = id, origin = "simulator-generated", simulation = Duel.SimulationVersion,
                    state = Duel.StateFormat, cut.Seed, cut.Staged, cut.EndTick, cut.FinalFingerprint,
                    archiveSha256 = Hash(recording), inputsSha256 = Hash(inputs), expectedSha256 = Hash(expected)
                }));

            private static (Duel Game, object Values, RecordedMatch Cut) ReadSaved(string id, string directory,
                byte[]? original = null, byte[]? authored = null)
            {
                try { return Decode(id, directory, original, authored); }
                catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
                {
                    throw new InvalidDataException($"Missing or malformed saved situation {id}.", error);
                }
            }

            private static (Duel Game, object Values, RecordedMatch Cut) Decode(string id, string directory,
                byte[]? original, byte[]? authored)
            {
                var recipe = ResolveRecipe(id);
                var folder = new DirectoryInfo(Path.GetFullPath(directory));
                ScenarioCase.RequireUnlinked(folder);
                var leaves = new[] { "expected.json", "inputs.json", "original.rcm", "source.json" };
                var files = folder.GetFileSystemInfos();
                if (files.Any(f => (f.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) ||
                    !leaves.SequenceEqual(files.Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal)))
                    throw new InvalidDataException($"Incomplete or unlisted situation content for {id}.");
                byte[] Leaf(string name, int limit = 1 << 20) => Read(Path.Combine(directory, name), limit);
                var inputs = Leaf("inputs.json");
                var values = JsonSerializer.Deserialize(inputs, recipe.Shape, Shapes) ??
                    throw new InvalidDataException($"Missing situation inputs for {id}.");
                var bytes = Leaf("original.rcm", RecordedMatch.FileLimit);
                var expected = Expected(recipe);
                var source = Leaf("source.json");
                if (original != null && !bytes.SequenceEqual(original) || authored != null && !inputs.SequenceEqual(authored) ||
                    !inputs.SequenceEqual(Details(recipe, values)) || !Leaf("expected.json").SequenceEqual(expected))
                    throw new InvalidDataException($"Saved situation {id} differs from the approved recipe.");
                using var metadata = JsonDocument.Parse(source);
                if (metadata.RootElement.ValueKind != JsonValueKind.Object ||
                    !metadata.RootElement.TryGetProperty("archiveSha256", out var sha) ||
                    sha.ValueKind != JsonValueKind.String || sha.GetString() != Hash(bytes))
                    throw new InvalidDataException($"Changed situation archive for {id}.");
                var cut = RecordedMatch.Read(bytes);
                if (!source.SequenceEqual(Source(id, cut, bytes, inputs, expected)) ||
                    cut.InputCount != (recipe.PreserveHistory ? 3 : 0))
                    throw new InvalidDataException($"Stale or mismatched situation {id}.");
                var cursor = cut.Timeline.Open(cut.Timeline.End);
                var game = cursor.VerifiedGame;
                if (cursor.Applied != cut.InputCount || game.Tick != cut.EndTick || !recipe.AtBoundary(game, values))
                    throw new InvalidDataException($"Wrong situation boundary for {id}: {recipe.Boundary}.");
                if (recipe.PreserveHistory)
                {
                    if (!game.CanWatch || cut.SnapshotEvery != game.Config.WeatherTicks ||
                        cut.FingerprintEvery != MatchRecording.DefaultFingerprintEvery ||
                        cut.Input(2).Origin != InputOrigin.Fixture || cut.Input(2).Tick != 0 || !cut.Input(2).Accepted)
                        throw new InvalidDataException("The staged crossing lost its Watch recording or encounter.");
                    for (int seat = 0; seat < 2; seat++)
                    {
                        var ready = cut.Input(seat);
                        if (ready.Origin != InputOrigin.Player || ready.Tick != 0 || ready.Seat != seat ||
                            !ready.Accepted || !ready.Order.Same(new Directive(Maneuver.Commit, 1)))
                            throw new InvalidDataException($"Missing original crossing deployment for seat {seat}.");
                    }
                }
                return (game, values, cut);
            }

            internal static (Duel Game, T Inputs) Load<T>(string id) where T : class
            {
                if (ResolveRecipe(id).Shape != typeof(T)) throw new InvalidDataException($"Wrong inputs for {id}.");
                var saved = ReadSaved(id, Path.Combine("Tests", "Fixtures", "Situations", id));
                Register(saved.Game, saved.Game.Continue(saved.Cut), id);
                Scenario.StartTimedGameplay(saved.Game);
                return (saved.Game, (T)saved.Values);
            }

            private static void Author(string id, string directory, bool save)
            {
                var recipe = ResolveRecipe(id);
                // Verification must never enter the shared user recording rotation.
                var outer = current.Value;
                var scope = new Scenario(id, $"Tools/scenario.sh fixture verify {directory}", null, true, null);
                current.Value = scope;
                try
                {
                    var (game, values) = recipe.Author();
                    var history = game.Recording ?? Record(game,
                        MatchRecording.DefaultSnapshotEvery, MatchRecording.DefaultFingerprintEvery);
                    var prefix = history.Capture();
                    RecordedMatch cut = prefix;
                    if (!recipe.PreserveHistory)
                    {
                        var isolated = game.CaptureCheckpoint().Restore();
                        isolated.RestoreKnowledge(game.CaptureKnowledge());
                        using var recording = id == "queued-intent" ? isolated.Record(7, 3, seed:prefix.Seed) :
                            isolated.Record(seed:prefix.Seed);
                        cut = recording.Capture();
                    }
                    if (cut.EndTick != prefix.EndTick || cut.FinalFingerprint != prefix.FinalFingerprint ||
                        cut.Staged != prefix.Staged || !recipe.AtBoundary(game, values))
                        throw new InvalidDataException($"Author missed {id}: {recipe.Boundary}.");
                    var bytes = cut.Encode();
                    var inputs = Details(recipe, values);
                    var expected = Expected(recipe);
                    if (save)
                    {
                        if (Directory.Exists(directory)) throw new IOException("Use a new fixture directory.");
                        DirectoryFor(directory);
                        void Write(string name, byte[] data) => Save(Path.Combine(directory, name), data);
                        Write("original.rcm", bytes);
                        Write("inputs.json", inputs);
                        Write("expected.json", expected);
                        Write("source.json", Source(id, cut, bytes, inputs, expected));
                    }
                    var restored = ReadSaved(id, directory, bytes, inputs);
                    restored.Cut.Verify();
                    VerifyEquivalent(id, game, restored.Game);
                    if (!save && values is DuelChecks.QueuedIntentInputs queue)
                    {
                        // Exercise the complete original stream and the rebased stream.
                        Register(restored.Game, restored.Game.Continue(restored.Cut), id);
                        DuelChecks.CheckQueuedIntent(game, queue);
                        DuelChecks.CheckQueuedIntent(restored.Game, (DuelChecks.QueuedIntentInputs)restored.Values);
                        VerifyEquivalent(id, game, restored.Game);
                    }
                    scope.Finish(publish:false);
                }
                finally
                {
                    current.Value = outer;
                    foreach (var trace in scope.matches) trace.Capture.Dispose();
                }
            }

            private static void VerifyEquivalent(string id, Duel original, Duel restored)
            {
                static byte[] Packet(Duel game, int seat)
                {
                    using var bytes = new MemoryStream();
                    using (var writer = new BinaryWriter(bytes, Encoding.UTF8, true))
                        DuelWire.WriteView(writer, game.View(seat));
                    return bytes.ToArray();
                }
                static MatchKnowledge Window(Duel game) =>
                    MatchKnowledge.Window(game, MatchRecording.Checkpoint(game, 0));
                if (!original.SaveState().SequenceEqual(restored.SaveState()) ||
                    !Window(original).SameWindow(Window(restored)) || original.SeatCount != restored.SeatCount ||
                    !Enumerable.Range(0, original.SeatCount).All(seat =>
                        Packet(original, seat).SequenceEqual(Packet(restored, seat))))
                    throw new InvalidDataException($"Saved situation {id} changed state, knowledge or a seat report.");
            }

            internal static string Prepare(string id, string root)
            {
                ResolveRecipe(id);
                var directory = Path.Combine(NewFolder("fixture-candidates", root), id);
                Author(id, directory, true);
                return directory;
            }

            internal static void VerifySaved(string directory) =>
                Author(Path.GetFileName(Path.TrimEndingDirectorySeparator(directory)), directory, false);
        }
    }
}
