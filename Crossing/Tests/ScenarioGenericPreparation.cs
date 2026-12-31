#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    internal sealed partial class Scenario
    {
        internal sealed partial class Situation
        {
            private sealed record OpeningInputs(int Format, int Simulation, int State, int RulesVersion,
                int MapVersion, string CapturedArchiveSha256, string Survey, int? Seed, bool Compact,
                int CoverCount, string Blueprint, int[] Rules, Side West, Side East, bool Solo,
                int RequestedDraw, int AssignedDraw, bool FreePlacement, StoredDeposit[] Deposits, int[] ReadySeats);

            private static T ReadPreparation<T>(string id) where T : class
            {
                var folder = new DirectoryInfo(Path.GetFullPath(Path.Combine("Tests", "Fixtures", "Situations", id)));
                ScenarioCase.RequireUnlinked(folder);
                var file = new FileInfo(Path.Combine(folder.FullName, "inputs.json"));
                if ((file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    throw new InvalidDataException("Linked opening recipe.");
                return JsonSerializer.Deserialize<T>(Read(file.FullName, 1 << 20), Shapes) ??
                    throw new InvalidDataException($"Missing preparation recipe {id}.");
            }

            // Simulation and State describe the captured archive, not the
            // independent declarative recipe. A changed output codec can
            // regenerate the same validated inputs through production.
            private static bool CurrentOpening(OpeningInputs inputs) =>
                inputs.Format == 1 && inputs.Simulation > 0 && inputs.State > 0 &&
                inputs.RulesVersion == RidgeConfig.Version && inputs.MapVersion == RidgeMap.Version &&
                inputs.CapturedArchiveSha256 is { Length:64 } && inputs.CapturedArchiveSha256.All(Uri.IsHexDigit);

            private static RidgeMap OpeningSurvey(OpeningInputs inputs)
            {
                if (!CurrentOpening(inputs)) throw new InvalidDataException("Stale opening recipe.");
                var survey = inputs.Survey switch
                {
                    "reference" => RidgeMap.Reference,
                    "generated" when inputs.Seed is int seed => RidgeMap.Generate(seed, inputs.Compact, inputs.CoverCount),
                    _ => throw new InvalidDataException("Unsupported opening survey.")
                };
                if (survey.Blueprint() != inputs.Blueprint || survey.SourceSeed != inputs.Seed ||
                    survey.CoverCount != inputs.CoverCount || (survey.Span != 0) != inputs.Compact ||
                    inputs.Deposits == null || inputs.Deposits.Length != survey.SiteTotal ||
                    inputs.Deposits.Any(row => row == null))
                    throw new InvalidDataException("Changed opening authority.");
                return survey.WithDeposits(inputs.Deposits.Select(row => (row.Id,row.X,row.Y)).ToArray(),
                    host:true, yields:inputs.Deposits.Select(row => row.YieldCode).ToArray());
            }

            private static Duel CreateOpening(OpeningInputs inputs)
            {
                if (!RidgeConfig.TryCreate(inputs.Rules, out var rules) ||
                    !Enum.IsDefined(inputs.West) || !Enum.IsDefined(inputs.East) || inputs.West == inputs.East ||
                    inputs.ReadySeats == null || !inputs.ReadySeats.SequenceEqual(new[] { 0, 1 }))
                    throw new InvalidDataException("Invalid paired opening recipe.");
                var survey = OpeningSurvey(inputs);
                if ((uint)inputs.RequestedDraw >= survey.PairedDrawCount)
                    throw new InvalidDataException("Invalid requested opening draw.");
                var game = Scenario.Open(Arena.Ridge, inputs.West, inputs.East, rules, inputs.Solo, survey,
                    deployments:inputs.RequestedDraw, freePlacement:inputs.FreePlacement);
                return game;
            }

            private static bool AtOpeningAuthority(Duel game, OpeningInputs inputs)
            {
                var terrain = game.CheckpointTerrain;
                if (!CurrentOpening(inputs) || !game.AllActiveSeatsReady ||
                    !RidgeConfig.TryCreate(inputs.Rules, out var rules) || !game.Config.Equals(rules) ||
                    !Enum.IsDefined(inputs.West) || !Enum.IsDefined(inputs.East) || inputs.West == inputs.East ||
                    !game.Participants.SameAs(RidgeRoster.Pair(inputs.West, inputs.East, inputs.Solo)) ||
                    terrain.FreePlacement != inputs.FreePlacement || terrain.Blueprint() != inputs.Blueprint ||
                    game.SourceSeed != inputs.Seed || terrain.CoverCount != inputs.CoverCount ||
                    (terrain.Span != 0) != inputs.Compact || (uint)inputs.RequestedDraw >= terrain.PairedDrawCount ||
                    game.StartDraw != inputs.AssignedDraw ||
                    inputs.Survey is not ("reference" or "generated") || !terrain.HasPrivateDeposits ||
                    inputs.Deposits == null || inputs.Deposits.Length != terrain.SiteTotal ||
                    inputs.ReadySeats == null || !inputs.ReadySeats.SequenceEqual(new[] { 0, 1 }))
                    return false;
                // The production decoder has already validated every row.
                // Compare the declared data without another terrain construction.
                for (int i = 0; i < terrain.SiteTotal; i++)
                {
                    var row = inputs.Deposits[i];
                    var site = terrain.Site(i);
                    if (row == null || row.Id != i || row.X != site.X || row.Y != site.Y ||
                        row.YieldCode != terrain.DepositYield(i)) return false;
                }
                return true;
            }

            private static OpeningInputs CaptureOpeningInputs(RecordedMatch cut, byte[] bytes,
                RidgeMap ground, Duel game, int requestedDraw)
            {
                if (!game.Participants.Paired || game.GuardSpeedMmPerSecond != Duel.GuardProjectileSpeed.Initial ||
                    !game.AllActiveSeatsReady || !ground.HasPrivateDeposits ||
                    !ground.SameSurvey(game.CheckpointTerrain) || !ground.SameDeposits(game.CheckpointTerrain))
                    throw new InvalidDataException("Unsupported recorded opening.");
                string survey = ground.SameSurvey(RidgeMap.Reference) ? "reference" : "generated";
                var rows = Enumerable.Range(0, ground.SiteTotal).Select(i =>
                {
                    var site = ground.Site(i);
                    return new StoredDeposit(i, site.X, site.Y, ground.DepositYield(i));
                }).ToArray();
                return new OpeningInputs(1, Duel.SimulationVersion, Duel.StateFormat, RidgeConfig.Version,
                    RidgeMap.Version, Hash(bytes), survey, cut.Seed, ground.Span != 0, ground.CoverCount,
                    ground.Blueprint(), game.Config.ToArray(), game.Participants[0].Faction, game.Participants[1].Faction,
                    game.Solo, requestedDraw, game.StartDraw, game.CheckpointTerrain.FreePlacement, rows, new[] { 0, 1 });
            }

            private static bool SameOutputVersion(OpeningInputs inputs) =>
                inputs.Simulation == Duel.SimulationVersion && inputs.State == Duel.StateFormat;

            [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
            private sealed record TimelineInputs<T>(OpeningInputs Opening, PreparationTimeline Timeline, T Outputs) where T : class;

            private static (Duel Game,TimelineInputs<T> Inputs) CaptureTimeline<T>(Func<(Duel Game,T Outputs)> original)
                where T : class
            {
                if (SemanticSetup.Observation is SemanticSetup.CaptureScope observer)
                {
                    var (game, outputs) = original();
                    return CaptureTimeline(game,outputs,observer);
                }
                using var semantic = SemanticSetup.BeginCapture();
                var (live, values) = original();
                return CaptureTimeline(live,values,semantic);
            }

            private static (Duel Game,TimelineInputs<T> Inputs) CaptureTimeline<T>(Duel game,T outputs,
                SemanticSetup.CaptureScope semantic) where T : class
            {
                if (game.Recording is not MatchRecording recording ||
                    game.Deployment is not RidgeDeployment deployment || game.Solo)
                    throw new InvalidDataException("Unsupported original timeline opening.");
                var cut = recording.Capture();
                var operations = semantic.Finish(game,cut);
                var timeline = PreparationTimeline.Capture(cut, operations);
                var cursor = cut.Timeline.Open(cut.Timeline.At(0, 0));
                var ground = cursor.VerifiedGame.CheckpointTerrain.DepositGround();
                if (cut.InputCount < RidgeCapacity.PairedSeats)
                    throw new InvalidDataException("Missing paired readiness.");
                for (int seat = 0; seat < RidgeCapacity.PairedSeats; ++seat)
                {
                    var row = cut.Input(seat);
                    if (row.Origin != InputOrigin.Player || row.Seat != seat || row.Tick != 0 ||
                        !row.Accepted || !row.Order.Same(new Directive(Maneuver.Commit, 1)))
                        throw new InvalidDataException("Changed original paired readiness.");
                }
                cursor.Advance(0, RidgeCapacity.PairedSeats);
                var opening = CaptureOpeningInputs(cut, cut.Encode(), ground, cursor.VerifiedGame,
                    deployment.RequestedDraw);
                return (game, new TimelineInputs<T>(opening, timeline, outputs));
            }

            // The temporary author is the exact original prefix. Its first real
            // execution produces the final canonical recipe; no second draw,
            // provisional shape, metadata rewrite or family-specific replay.
            private static Recipe DefineTimeline<T>(string id, string boundary, Func<Duel,T,bool>? atBoundary = null,
                Func<(Duel Game,T Outputs)>? original = null, bool captureFromCaller = false,
                bool assertionTrace = false, bool markerCapture = false, bool inheritedCapture = false) where T : class =>
                Define<TimelineInputs<T>>(() =>
                {
                    var inputs = ReadPreparation<TimelineInputs<T>>(id);
                    if (inputs.Opening == null || inputs.Timeline == null || inputs.Outputs == null || inputs.Opening.Solo)
                        throw new InvalidDataException("Unsupported preparation timeline.");
                    var authored = CreateOpening(inputs.Opening);
                    inputs.Timeline.Replay(authored, SameOutputVersion(inputs.Opening));
                    if (authored.Deployment is not RidgeDeployment assigned ||
                        assigned.RequestedDraw != inputs.Opening.RequestedDraw ||
                        authored.StartDraw != inputs.Opening.AssignedDraw)
                        throw new InvalidDataException("Changed timeline deployment authority.");
                    return (authored, inputs);
                }, boundary,
                    (game, inputs) => inputs.Opening != null && inputs.Timeline != null && inputs.Outputs != null &&
                        game.Tick == inputs.Timeline.EndTick && AtOpeningAuthority(game, inputs.Opening) &&
                        (atBoundary == null || atBoundary(game, inputs.Outputs)),
                    historyCursor:inputs => inputs.Timeline.Applied,
                    verifyTypedHistory:(game, cut, inputs) =>
                    {
                        bool sameOutput = SameOutputVersion(inputs.Opening);
                        inputs.Timeline.Verify(cut, sameOutput);
                        if (sameOutput && Hash(cut.Encode()) != inputs.Opening.CapturedArchiveSha256)
                            throw new InvalidDataException("Changed captured preparation archive.");
                    }) with
                    {
                        CaptureTimeline = original != null || captureFromCaller || markerCapture,
                        MarkerCapture = markerCapture,
                        MarkerLocals = markerCapture ? values => ((TimelineInputs<T>)values).Outputs : null,
                        InheritedCapture = captureFromCaller || inheritedCapture,
                        AssertionTrace = assertionTrace,
                        CaptureOriginal = original == null ? null : () =>
                        {
                            var captured = CaptureTimeline(original!);
                            return (captured.Game,(object)captured.Inputs);
                        }
                    };

            // A marker is an observation of an already-executing original
            // test. It does not replace its prefix, assert success, or count
            // as an independent converted gameplay branch.
            internal static bool UsesInheritedCapture(string id) => ResolveRecipe(id).InheritedCapture;

            private sealed class MarkerCaptureRun
            {
                internal readonly string Folder;
                internal readonly System.Collections.Generic.Dictionary<string,string> Status;
                internal readonly System.Collections.Generic.List<AssertionObservation> Assertions = new();
                internal readonly System.Collections.Generic.Dictionary<string,int> AssertionCursors = new(StringComparer.Ordinal);
                internal bool Capturing;
                internal MarkerCaptureRun(string folder,string[] ids)
                {
                    Folder=folder;
                    Status=ids.ToDictionary(id => id,_ => "unreached",StringComparer.Ordinal);
                }

                internal void Observe<T>(string id,Duel game,T outputs,
                    SemanticSetup.CaptureScope observer,MatchRecording? recording) where T : class
                {
                    string accepted=Path.Combine(Folder,"accepted",id);
                    string rejected=Path.Combine(Folder,"rejected",id);
                    if (Status[id] != "unreached")
                    {
                        if (Status[id] == "accepted")
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(rejected)!);
                            Directory.Move(accepted,rejected);
                        }
                        Status[id]="rejected";
                        AssertionCursors.Remove(id);
                        Console.Error.WriteLine($"Duplicate preparation marker {id}; no occurrence selected.");
                        return;
                    }
                    int assertionCursor=Assertions.Count;
                    Capturing=true;
                    try
                    {
                        if (recording == null)
                            throw new InvalidDataException("No actual recorder.");
                        var captured=CaptureTimeline(game,outputs,observer);
                        SavePreparedCut(id,rejected,game,captured.Inputs,recording,save:true);
                        Directory.CreateDirectory(Path.GetDirectoryName(accepted)!);
                        Directory.Move(rejected,accepted);
                        Status[id]="accepted";
                        AssertionCursors.Add(id,assertionCursor);
                    }
                    catch (Exception error) when (error is InvalidDataException or InvalidOperationException or ArgumentException)
                    {
                        // An unsupported observation is not a new gameplay
                        // assertion. Retain any artifacts but continue the
                        // original test, including its actual failure.
                        Status[id]="rejected";
                        Console.Error.WriteLine($"Rejected preparation marker {id}: {error.Message}");
                    }
                    finally { Capturing=false; }
                }
            }

            private static readonly System.Threading.AsyncLocal<MarkerCaptureRun?> markerCapture = new();

            internal static bool WantsPreparationMarker(string id) =>
                (markerCapture.Value?.Status.ContainsKey(id) == true ||
                 comparison.Value?.Captures(id) == true) && ResolveRecipe(id).MarkerCapture;

            internal static void CaptureMarkers(string key,string destination,string[] ids)
            {
                var pieces=key.Split('.',2);
                if (!OwnsRecordingRoot(Home) || markerCapture.Value != null || comparison.Value != null ||
                    pieces.Length != 2 || !Checks.CanRecordCase(pieces[0],pieces[1]) ||
                    ids.Length == 0 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length ||
                    !ids.All(id => Known(id) && ResolveRecipe(id).MarkerCapture))
                    throw new InvalidDataException("Expected an exact local marker observation scope.");
                string final=Path.GetFullPath(destination);
                if (Directory.Exists(final) || File.Exists(final))
                    throw new IOException("Use a fresh marker capture output.");
                string pending=NewFolder("fixture-captures",Path.GetDirectoryName(final));
                var run=new MarkerCaptureRun(pending,ids);
                markerCapture.Value=run;
                try
                {
                    using var observation=SemanticSetup.BeginCapture(multiple:true);
                    // Ordinary saved fixtures and original assertion paths
                    // execute normally. No required conversion case binding.
                    Checks.RepeatCase(pieces[0],pieces[1]);
                }
                finally
                {
                    markerCapture.Value=null;
                    Directory.Move(pending,final);
                    // One actual case assertion sequence, with each accepted
                    // marker's index into it. No operand re-evaluation or
                    // duplicate trace copy for each marker in a shared world.
                    try
                    {
                        string trace=DirectoryFor(Path.Combine(Home,"preparation-assertions"));
                        Write(trace,"marker-observation-sequence.json",run.Assertions);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        // The launcher refuses missing observation evidence;
                        // never replace an ordinary test's thrown failure.
                        Console.Error.WriteLine("Could not retain marker assertion sequence: "+error.Message);
                    }
                    foreach (var row in run.Status)
                    {
                        Console.WriteLine($"MARKER_STATUS {row.Key} {row.Value}");
                        if (run.AssertionCursors.TryGetValue(row.Key,out int cursor))
                            Console.WriteLine($"MARKER_ASSERTION_CURSOR {row.Key} {cursor}");
                    }
                    int Count(string value) => run.Status.Values.Count(item => item==value);
                    Console.WriteLine($"CAPTURE_MARKERS {key} observed={Count("accepted")} rejected={Count("rejected")} unreached={Count("unreached")}");
                }
            }

            internal static void MarkPreparation<T>(string id,Duel game,T outputs) where T : class
            {
                if (!WantsPreparationMarker(id) ||
                    SemanticSetup.Observation is not SemanticSetup.CaptureScope observer ||
                    ResolveRecipe(id).Shape != typeof(TimelineInputs<T>))
                    throw new InvalidDataException("Unexpected named preparation marker.");
                if (markerCapture.Value is MarkerCaptureRun observation)
                {
                    observation.Observe(id,game,outputs,observer,game.Recording as MatchRecording);
                    return;
                }
                if (comparison.Value is not Comparison run || game.Recording is not MatchRecording recording)
                    throw new InvalidDataException("Unexpected named preparation marker recording.");
                var captured = CaptureTimeline(game,outputs,observer);
                run.Mark(id,game,captured.Inputs,recording);
            }

            private static (Duel Game,object Values,RecordedMatch Cut,byte[] Bytes,byte[]? ReplayedDigest)
                ReadPreparationMarker(string id,string directory)
            {
                if (!ResolveRecipe(id).MarkerCapture || Path.GetFileName(Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(directory))) != id)
                    throw new InvalidDataException("Expected the named original preparation marker.");
                var folder=new DirectoryInfo(Path.GetFullPath(directory));
                ScenarioCase.RequireUnlinked(folder);
                string archive=Path.Combine(folder.FullName,"original.rcm");
                if ((File.GetAttributes(archive)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                    throw new InvalidDataException("Linked marker archive.");
                // The original argument requires full forward verification
                // from opening, never only a late checkpoint.
                return ReadSaved(id,folder.FullName,Read(archive,RecordedMatch.FileLimit));
            }

            internal static (Duel Game,T Outputs) ForkPreparationMarker<T>(string id,string directory) where T : class
            {
                var saved=ReadPreparationMarker(id,directory);
                if (saved.Values is not TimelineInputs<T> inputs)
                    throw new InvalidDataException("Wrong typed locals for named marker.");
                var fork=saved.Cut.Timeline.Open(saved.Cut.Timeline.At(saved.Cut.EndTick,saved.Cut.InputCount)).VerifiedGame;
                if (ReferenceEquals(saved.Game,fork))
                    throw new InvalidDataException("Named marker fork reused a mutable world.");
                VerifyEquivalent(id,saved.Game,fork);
                return (fork,inputs.Outputs);
            }

            internal static void VerifyPreparationMarker(string id,string directory,int tick,int applied,string? output)
            {
                var saved=ReadPreparationMarker(id,directory);
                var cut=saved.Cut;
                if (tick == -1 && applied == -1) { tick=cut.EndTick; applied=cut.InputCount; }
                else if (tick < 0 || applied < 0)
                    throw new InvalidDataException("Specify both exact marker fork tick and input cursor.");
                var point=cut.Timeline.At(tick,applied);
                var fork=cut.Timeline.Open(point).VerifiedGame;
                bool atMarker=tick==cut.EndTick && applied==cut.InputCount;
                Duel original=saved.Game;
                if (!atMarker)
                {
                    var origin=cut.Timeline.Open(cut.Timeline.At(cut.StartTick,0));
                    origin.Advance(tick,applied);
                    original=origin.VerifiedGame;
                }
                if (ReferenceEquals(original,fork))
                    throw new InvalidDataException("Marker fork reused a mutable world.");
                VerifyEquivalent(id,original,fork);
                if (output != null)
                {
                    // Existing production Window supports any stable position
                    // and preserves the exact knowledge cut. No hand-crafted
                    // checkpoint or original archive rewrite.
                    var clip=cut.Window(tick,tick,applied,applied);
                    var bytes=clip.Encode();
                    var decoded=RecordedMatch.Read(bytes);
                    var reopened=decoded.Timeline.Open(decoded.Timeline.At(tick,0)).VerifiedGame;
                    VerifyEquivalent(id,fork,reopened);
                    Save(Path.GetFullPath(output),bytes);
                }
                // Locals belong to the named marker, not an arbitrary earlier
                // position. The typed generic API above returns them exactly.
                Console.WriteLine($"MARKER_FORK {id} tick={tick} operation={applied} typedLocals={atMarker} fingerprint={Hash(fork.SaveState())}");
                if (atMarker)
                {
                    var outputs=ResolveRecipe(id).MarkerLocals?.Invoke(saved.Values) ??
                        throw new InvalidDataException("Missing actual typed marker locals.");
                    Console.WriteLine("MARKER_LOCALS "+JsonSerializer.Serialize(outputs,outputs.GetType()));
                }
            }

            internal static (Duel Game,T Outputs) LoadTimeline<T>(string id,
                Func<(Duel Game,T Outputs)>? original = null) where T : class
            {
                var saved = Load<TimelineInputs<T>>(id,
                    captureAuthor:original == null ? null : () => CaptureTimeline(original));
                // A later named marker in an already loaded data-backed
                // world inherits that exact verified semantic journal.
                if (SemanticSetup.Observation is SemanticSetup.CaptureScope observer &&
                    comparison.Value?.ShouldAuthor(id) != true)
                    observer.Seed(saved.Game,saved.Inputs.Timeline.Steps.OfType<FixturePreparation>()
                        .Select(step => step.Operation).ToArray());
                return (saved.Game,saved.Inputs.Outputs);
            }

        }
    }
}
