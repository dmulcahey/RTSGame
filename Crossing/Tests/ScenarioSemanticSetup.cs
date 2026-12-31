#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Threading;

namespace Crossing
{
    internal sealed partial class Scenario
    {
        // The operation describes how to reproduce a fixture edit through
        // its existing semantic helper. The digest is evidence only: it is
        // never loaded into the live world or used to replace game state.
        // Test-only semantic fixture operations. Unknown fixture edits
        // fail closed until explicitly represented through their real helper.
        internal static partial class SemanticSetup
        {
            private static readonly AsyncLocal<CaptureScope?> active = new();

            internal static CaptureScope? Observation => active.Value is { Multiple:true } scope ? scope : null;

            internal static CaptureScope BeginCapture(bool multiple = false)
            {
                if (active.Value != null)
                    throw new InvalidOperationException("Nested semantic preparation capture.");
                var scope = new CaptureScope(multiple);
                active.Value = scope;
                return scope;
            }

            internal sealed class CaptureScope : IDisposable
            {
                private readonly int thread = Environment.CurrentManagedThreadId;
                private readonly List<PreparationOperation> operations = new();
                private readonly Dictionary<Duel,List<PreparationOperation>>? observed;
                private readonly Dictionary<Duel,string> unsupported = new();
                private readonly Dictionary<Duel,int> restoredDraws = new();
                internal bool Multiple => observed != null;
                internal bool OwningThread => thread == Environment.CurrentManagedThreadId;
                internal CaptureScope(bool multiple)
                {
                    if (multiple) observed = new();
                }
                private Duel? owner;
                private bool finished, disposed;

                private void RequireActive()
                {
                    if (disposed || finished || active.Value != this || thread != Environment.CurrentManagedThreadId)
                        throw new InvalidOperationException("Semantic preparation capture is not active on its owning thread.");
                }

                internal void Bind(Duel game)
                {
                    RequireActive();
                    if (observed != null)
                    {
                        if (!observed.ContainsKey(game)) observed.Add(game,new List<PreparationOperation>());
                        return;
                    }
                    if (owner != null && !ReferenceEquals(owner, game))
                        throw new InvalidDataException("A semantic preparation capture may own only one game.");
                    owner = game;
                }

                internal void Add(Duel game, Func<PreparationOperation> operation)
                {
                    Bind(game);
                    try { (observed == null ? operations : observed[game]).Add(operation()); }
                    catch (InvalidDataException error) when (Multiple)
                    {
                        // Observation must not change unrelated original work.
                        // The affected marker fails admission if ever requested.
                        unsupported[game]=error.Message;
                    }
                }

                internal void Seed(Duel game,int requestedDraw,PreparationOperation[] prefix)
                {
                    if (!Multiple || observed!.ContainsKey(game))
                        throw new InvalidDataException("Duplicate semantic observation source.");
                    Bind(game);
                    var existing=Recording(game).Capture();
                    VerifyFixtureHistory(existing,prefix);
                    observed[game].AddRange(prefix);
                    // A restored match need not retain a live deployment owner.
                    // The requested draw came from this game's verified opening.
                    restoredDraws.Add(game,requestedDraw);
                }

                internal int? RequestedDraw(Duel game) =>
                    restoredDraws.TryGetValue(game,out int draw) ? draw : game.Deployment?.RequestedDraw;

                // Preserve only actual semantic operations captured from this
                // original world. Promotion validates the selected prefix;
                // unsupported later edits need not erase an earlier marker.
                internal PreparationOperation[] ObservedOperations(Duel game) =>
                    Multiple && observed!.TryGetValue(game,out var values) ? values.ToArray() :
                    Array.Empty<PreparationOperation>();

                internal PreparationOperation[] Finish(Duel game, RecordedMatch cut)
                {
                    Bind(game);
                    if (unsupported.TryGetValue(game,out string? reason))
                        throw new InvalidDataException("Unsupported observed fixture: "+reason);
                    if (!game.Participants.Paired)
                        throw new InvalidDataException("Semantic preparation requires an ordinary pair.");
                    var current = Recording(game);
                    if (cut.EndTick != game.Tick || cut.InputCount != current.InputCount)
                        throw new InvalidDataException("Changed preparation marker cursor.");
                    var result = (observed == null ? operations : observed[game]).ToArray();
                    VerifyFixtureHistory(cut, result);
                    if (!Multiple) finished = true;
                    return result;
                }

                public void Dispose()
                {
                    if (disposed) return;
                    if (active.Value != this || thread != Environment.CurrentManagedThreadId)
                        throw new InvalidOperationException("Semantic preparation capture has lost its owner.");
                    active.Value = null;
                    disposed = true;
                }
            }

            internal sealed record CapturePoint(CaptureScope Owner, Duel Game,
                MatchRecording Recording, int Tick, int Cursor);

            // In normal checks there is no capture and no additional
            // serialization, replay or allocation at the helper boundary.
            internal static CapturePoint? Before(Duel game)
            {
                var scope = active.Value;
                if (scope == null) return null;
                if (scope.Multiple && (!scope.OwningThread || !game.Participants.Paired ||
                    game.Recording is not MatchRecording source || source.EditDepth != 0 ||
                    source.HasRolled || source.AbsoluteInputCount != source.InputCount || source.Error != null))
                    return null;
                scope.Bind(game);
                var recording = Recording(game);
                return new CapturePoint(scope, game, recording, game.Tick, recording.InputCount);
            }

            private static MatchRecording Recording(Duel game)
            {
                if (game.Recording is not MatchRecording recording || recording.EditDepth != 0 ||
                    recording.HasRolled || recording.AbsoluteInputCount != recording.InputCount ||
                    recording.Error != null)
                    throw new InvalidDataException("Semantic preparation requires an intact, unsegmented recorder.");
                return recording;
            }

            private static string FixtureDigest(MatchInput input, int tick)
            {
                if (input.Origin != InputOrigin.Fixture || input.Tick != tick || !input.Accepted ||
                    input.Seat != -1 || input.Data == null || input.Data.Length == 0)
                    throw new InvalidDataException("Expected one recorded semantic fixture edit.");
                return Convert.ToHexString(SHA256.HashData(input.Data));
            }

            private static string CompletedFixture(Duel game, MatchRecording original, int tick, int cursor)
            {
                var recording = Recording(game);
                if (!ReferenceEquals(recording, original) || game.Tick != tick ||
                    recording.InputCount != checked(cursor + 1))
                    throw new InvalidDataException("A semantic preparation helper must emit exactly one same-tick fixture input.");
                return FixtureDigest(recording.Input(cursor), tick);
            }

            internal static void RecordCharter(CapturePoint? point, Duel game, int seat, int branch)
            {
                if (point == null) return;
                if (!ReferenceEquals(point.Game, game)) throw new InvalidDataException("Changed charter fixture owner.");
                point.Owner.Add(game, () => new CharterPreparation(point.Tick, point.Cursor,
                    CompletedFixture(game, point.Recording, point.Tick, point.Cursor), seat, branch));
            }

            internal static void RecordActor(CapturePoint? point, Duel game, int seat, Hull kind, int x, int y, int id)
            {
                if (point == null) return;
                if (!ReferenceEquals(point.Game, game)) throw new InvalidDataException("Changed actor fixture owner.");
                point.Owner.Add(game, () => new ActorPreparation(point.Tick, point.Cursor,
                    CompletedFixture(game, point.Recording, point.Tick, point.Cursor), seat, kind, x, y, id));
            }

            internal static void RecordGenerated(CapturePoint point, Duel game,
                Func<int, int, string, PreparationOperation> create)
            {
                if (!ReferenceEquals(point.Game, game))
                    throw new InvalidDataException("Changed generated semantic fixture owner.");
                point.Owner.Add(game, () => create(point.Tick, point.Cursor,
                    CompletedFixture(game, point.Recording, point.Tick, point.Cursor)));
            }

            internal static void VerifyFixtureHistory(RecordedMatch source, PreparationOperation[] operations,
                bool sameOutputVersion = true)
            {
                if (operations is { Length:0 } && !source.Staged &&
                    !source.StagedAtStart && source.StartTick == 0)
                {
                    for (int i = 0; i < source.InputCount; ++i)
                        if (source.Input(i).Origin == InputOrigin.Fixture)
                            throw new InvalidDataException("Missing semantic fixture operations.");
                    return;
                }
                if (operations == null || operations.Length == 0 || source.StagedAtStart ||
                    !source.Staged || source.StartTick != 0)
                    throw new InvalidDataException("Expected an originally ordinary, subsequently staged preparation.");
                int next = 0;
                for (int i = 0; i < source.InputCount; ++i)
                {
                    var row = source.Input(i);
                    if (row.Origin != InputOrigin.Fixture) continue;
                    if (next == operations.Length || operations[next] is not PreparationOperation operation ||
                        operation.InputIndex != i || operation.Tick != row.Tick)
                        throw new InvalidDataException($"Missing or changed semantic fixture input {i}.");
                    ValidateOperation(operation, RidgeCapacity.PairedSeats);
                    string actualDigest = FixtureDigest(row, operation.Tick);
                    if (sameOutputVersion && actualDigest != operation.FixtureSha256)
                        throw new InvalidDataException($"Changed semantic fixture payload {i}.");
                    ++next;
                }
                if (next != operations.Length)
                    throw new InvalidDataException("Extra, repeated or unordered semantic fixture operations.");
            }

            private static void ValidateOperation(PreparationOperation operation, int seats)
            {
                if (operation == null || operation.Tick < 0 || operation.InputIndex < 0 || operation.FixtureSha256 == null ||
                    operation.FixtureSha256.Length != 64)
                    throw new InvalidDataException("Invalid semantic fixture position or digest.");
                foreach (char digit in operation.FixtureSha256)
                    if (!Uri.IsHexDigit(digit))
                        throw new InvalidDataException("Invalid semantic fixture digest.");
                ValidatePayload(operation,seats);
            }

            internal static void ReplayFixture(Duel game, PreparationOperation operation, bool sameOutputVersion = true)
            {
                if (active.Value != null)
                    throw new InvalidOperationException("Cannot replay a semantic fixture inside capture.");
                if (!game.Participants.Paired)
                    throw new InvalidDataException("Semantic preparation requires an ordinary pair.");
                ValidateOperation(operation, game.SeatCount);
                var recorder = Recording(game);
                if (game.Tick != operation.Tick || recorder.InputCount != operation.InputIndex)
                    throw new InvalidDataException("Changed semantic fixture clock or input cursor.");

                // Invoke the identical validated helper, not a raw checkpoint
                // replacement. An illegal placement or wrong identity fails.
                ReplayPayload(game,operation);
                string actualDigest = CompletedFixture(game, recorder, operation.Tick, operation.InputIndex);
                // Binary evidence is tied to the proven output revision. A
                // deliberate codec requalification still executes the same
                // typed operation and checks the new recorder's exact cursor.
                if (sameOutputVersion && actualDigest != operation.FixtureSha256)
                    throw new InvalidDataException("Reproduced semantic fixture differs from its original recorded input.");
            }
        }
    }
}
