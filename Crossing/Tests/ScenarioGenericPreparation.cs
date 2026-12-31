#nullable enable
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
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
                var (opening,timeline)=CaptureTimelineInputs(cut,operations,deployment.RequestedDraw);
                return (game,new TimelineInputs<T>(opening,timeline,outputs));
            }

            private static (OpeningInputs Opening,PreparationTimeline Timeline) CaptureTimelineInputs(
                RecordedMatch cut,PreparationOperation[] operations,int requestedDraw)
            {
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
                var opening = CaptureOpeningInputs(cut, cut.Encode(), ground, cursor.VerifiedGame,requestedDraw);
                return (opening,timeline);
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
                        MarkerInputs = markerCapture ? (opening,timeline,outputs) => new TimelineInputs<T>(opening,timeline,
                            JsonSerializer.Deserialize<T>(outputs.GetRawText(),Shapes) ??
                                throw new InvalidDataException("Missing typed marker inputs.")) : null,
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

            // Observation records the live endpoint once. The case already owns
            // and verifies one actual journal per world; marker indices do not
            // duplicate that archive or regenerate any procedural prefix.
            [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
            private sealed record RawMarker(string Id,int Tick,int Applied,string State,string Knowledge,
                string Reports,JsonElement Outputs,int AssertionCursor,int? Occurrence = null)
            {
                internal string Key => OccurrenceKey(Id,Occurrence);
            }

            private static string OccurrenceKey(string id,int? occurrence) => occurrence is int ordinal
                ? id+"@"+ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture) : id;
            [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
            private sealed record ObservedWorld(string Archive,string ArchiveSha256,int Simulation,int StateVersion,
                string ScaleRevision,int? RequestedDraw,PreparationOperation[] Operations,RawMarker[] Markers);
            private sealed record PendingMarker(Duel Game,MatchRecording Recorder,RawMarker Marker);

            private sealed class MarkerCaptureRun
            {
                internal readonly HashSet<string> Requested;
                private readonly HashSet<string> occurrenceSites;
                private readonly Dictionary<string,int> occurrences = new(StringComparer.Ordinal);
                internal readonly Dictionary<string,string> Status;
                internal readonly List<AssertionObservation> Assertions = new();
                internal readonly Dictionary<string,int> AssertionCursors = new(StringComparer.Ordinal);
                private readonly Dictionary<string,PendingMarker> pending = new(StringComparer.Ordinal);
                private readonly Dictionary<MatchRecording,RecordedMatch> verified = new();
                private readonly List<ObservedWorld> worlds = new();
                internal bool Capturing;
                internal MarkerCaptureRun(string[] ids,string[] discovery)
                {
                    Requested=ids.ToHashSet(StringComparer.Ordinal);
                    occurrenceSites=discovery.ToHashSet(StringComparer.Ordinal);
                    Status=ids.ToDictionary(id => id,_ => "unreached",StringComparer.Ordinal);
                }

                private void Reject(string id,string reason)
                {
                    Status[id]="rejected";
                    AssertionCursors.Remove(id);
                    Console.Error.WriteLine($"Rejected preparation marker {id}: {reason}");
                }

                internal void Observe<T>(string id,Duel game,T outputs,MatchRecording? recording) where T : class
                {
                    // Static source-site discovery is explicitly different
                    // from a fixed named marker. Every reached occurrence is
                    // indexed before attempting capture, including rejection.
                    int? occurrence=null;
                    if (occurrenceSites.Contains(id))
                    {
                        int ordinal=occurrences.GetValueOrDefault(id);
                        occurrences[id]=checked(ordinal+1);
                        if (ordinal==0) Status.Remove(id);
                        occurrence=ordinal;
                    }
                    string key=OccurrenceKey(id,occurrence);
                    if (occurrence.HasValue) Status.Add(key,"unreached");
                    else if (Status[key] != "unreached")
                    {
                        Reject(key,"duplicate occurrence; no occurrence selected");
                        return;
                    }
                    int assertionCursor=Assertions.Count;
                    Capturing=true;
                    try
                    {
                        if (recording == null || !ReferenceEquals(game.Recording,recording) ||
                            recording.EditDepth != 0 || recording.HasRolled ||
                            recording.AbsoluteInputCount != recording.InputCount || recording.Error != null)
                            throw new InvalidDataException("Expected an intact stable recorder cursor.");
                        var state=Comparison.State(game,Array.Empty<byte>());
                        var marker=new RawMarker(id,game.Tick,recording.InputCount,state.World,state.Knowledge,
                            state.Reports,JsonSerializer.SerializeToElement(outputs,Shapes),assertionCursor,occurrence);
                        pending.Add(key,new PendingMarker(game,recording,marker));
                        Status[key]="pending";
                    }
                    catch (Exception error) when (error is InvalidDataException or InvalidOperationException or ArgumentException)
                    {
                        Reject(key,error.Message);
                    }
                    finally { Capturing=false; }
                }

                private PendingMarker[] For(Duel game,MatchRecording recorder) =>
                    pending.Values.Where(row => ReferenceEquals(row.Game,game) &&
                        ReferenceEquals(row.Recorder,recorder) && Status[row.Marker.Key]=="pending")
                        .OrderBy(row => row.Marker.Tick).ThenBy(row => row.Marker.Applied).ToArray();

                internal bool Verify(Duel game,MatchRecording recorder,RecordedMatch history,
                    Action<int,int>? progress,RidgeMap? terrain)
                {
                    var rows=For(game,recorder);
                    if (rows.Length==0) return false;
                    if (verified.TryGetValue(recorder,out var same) && ReferenceEquals(same,history)) return true;
                    verified.Remove(recorder);
                    var valid=new List<PendingMarker>();
                    var points=new List<MatchPosition>();
                    foreach (var row in rows)
                    {
                        try
                        {
                            var point=history.Timeline.At(row.Marker.Tick,row.Marker.Applied);
                            valid.Add(row);
                            points.Add(point);
                        }
                        catch (Exception error) when (error is ArgumentException or InvalidDataException)
                        { Reject(row.Marker.Key,"not in the retained stable history: "+error.Message); }
                    }
                    if (points.Count==0) return false;
                    int next=0;
                    Capturing=true;
                    try
                    {
                        // Keep ordinary replay failure semantics. A marker's
                        // own mismatch rejects only that observation.
                        VerifyHistory(history,progress,terrain,points,cursor =>
                        {
                            var mark=valid[next++].Marker;
                            try { CheckRawEndpoint(mark,cursor.VerifiedGame); }
                            catch (Exception error) when (error is InvalidDataException or InvalidOperationException or ArgumentException)
                            { Reject(mark.Key,error.Message); }
                        });
                        if (next!=valid.Count)
                            throw new InvalidDataException("Incomplete marker verification traversal.");
                        verified[recorder]=history;
                    }
                    finally { Capturing=false; }
                    return true;
                }

                internal void Bind(Duel game,MatchRecording recorder,RecordedMatch history,string path)
                {
                    if (!verified.TryGetValue(recorder,out var actual) || !ReferenceEquals(actual,history)) return;
                    var rows=For(game,recorder);
                    if (rows.Length==0) return;
                    try
                    {
                        string relative=Path.GetRelativePath(Home,Path.GetFullPath(path));
                        if (Path.IsPathFullyQualified(relative) || relative==".." ||
                            relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal) ||
                            (File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                            throw new InvalidDataException("Expected the case-owned retained history.");
                        using var stream=File.OpenRead(path);
                        string archiveHash=Convert.ToHexString(SHA256.HashData(stream));
                        var operations=SemanticSetup.Observation?.ObservedOperations(game) ??
                            Array.Empty<PreparationOperation>();
                        var marks=rows.Select(row => row.Marker).ToArray();
                        worlds.Add(new ObservedWorld(relative,archiveHash,Duel.SimulationVersion,history.StateVersion,
                            history.Scale.PhysicalRevision,game.Deployment?.RequestedDraw,operations,marks));
                        foreach (var row in marks)
                        {
                            Status[row.Key]="accepted";
                            AssertionCursors.Add(row.Key,row.AssertionCursor);
                        }
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        foreach (var row in rows) Reject(row.Marker.Key,error.Message);
                    }
                }

                internal ObservedWorld[] Results()
                {
                    foreach (var row in Status.Where(row => row.Value=="pending").ToArray())
                        Reject(row.Key,"no retained independently verified owner history");
                    return worlds.Select(world => world with
                        { Markers=world.Markers.Where(row => Status[row.Key]=="accepted").ToArray() })
                        .Where(world => world.Markers.Length!=0).ToArray();
                }
            }

            internal static bool VerifyMarkerHistory(Duel game,MatchRecording recorder,RecordedMatch history,
                Action<int,int>? progress,RidgeMap? terrain) =>
                markerCapture.Value?.Verify(game,recorder,history,progress,terrain)==true;

            internal static void BindMarkerHistory(Duel game,MatchRecording recorder,RecordedMatch history,string path) =>
                markerCapture.Value?.Bind(game,recorder,history,path);

            private static readonly System.Threading.AsyncLocal<MarkerCaptureRun?> markerCapture = new();

            internal static bool WantsPreparationMarker(string id) =>
                markerCapture.Value?.Requested.Contains(id) == true && ResolveRecipe(id).MarkerCapture;

            internal static void CaptureMarkers(string key,string destination,string[] ids,string[] occurrences)
            {
                var pieces=key.Split('.',2);
                if (!OwnsRecordingRoot(Home) || markerCapture.Value != null || comparison.Value != null ||
                    pieces.Length != 2 || !Checks.CanRecordCase(pieces[0],pieces[1]) ||
                    ids.Length == 0 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length ||
                    occurrences.Distinct(StringComparer.Ordinal).Count()!=occurrences.Length ||
                    occurrences.Any(id => !ids.Contains(id,StringComparer.Ordinal)) ||
                    !ids.All(id => Known(id) && ResolveRecipe(id).MarkerCapture))
                    throw new InvalidDataException("Expected an exact local marker observation scope.");
                string final=Path.GetFullPath(destination);
                if (Directory.Exists(final) || File.Exists(final))
                    throw new IOException("Use a fresh marker capture output.");
                string pending=NewFolder("fixture-captures",Path.GetDirectoryName(final));
                var run=new MarkerCaptureRun(ids,occurrences);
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
                    // The index points to the ordinary retained history files
                    // inside the case-owned recording root. No archive copy.
                    try
                    {
                        Write(pending,"markers.json",run.Results());
                        Directory.Move(pending,final);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        Console.Error.WriteLine("Could not retain marker index: "+error.Message);
                    }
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
                if (!WantsPreparationMarker(id) || markerCapture.Value is not MarkerCaptureRun observation ||
                    ResolveRecipe(id).Shape != typeof(TimelineInputs<T>))
                    throw new InvalidDataException("Unexpected named preparation marker.");
                observation.Observe(id,game,outputs,game.Recording as MatchRecording);
            }

            private static void CheckRawEndpoint(RawMarker marker,Duel game)
            {
                var endpoint=Comparison.State(game,Array.Empty<byte>());
                if (endpoint.World!=marker.State || endpoint.Knowledge!=marker.Knowledge ||
                    endpoint.Reports!=marker.Reports)
                    throw new InvalidDataException("Actual live marker differs from production replay.");
            }

            private static (ObservedWorld World,RawMarker Marker,RecordedMatch History,object Outputs)
                ReadRawMarker(string id,string directory,string records,int? occurrence = null)
            {
                var recipe=ResolveRecipe(id);
                if (!recipe.MarkerCapture)
                    throw new InvalidDataException("Expected a registered observation marker.");
                var indexFolder=new DirectoryInfo(Path.GetFullPath(directory));
                var recordsFolder=new DirectoryInfo(Path.GetFullPath(records));
                ScenarioCase.RequireUnlinked(indexFolder);
                ScenarioCase.RequireUnlinked(recordsFolder);
                string index=Path.Combine(indexFolder.FullName,"markers.json");
                if ((File.GetAttributes(index)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                    throw new InvalidDataException("Linked marker index.");
                var worlds=JsonSerializer.Deserialize<ObservedWorld[]>(Read(index)) ??
                    throw new InvalidDataException("Missing observation index.");
                var selected=worlds.SelectMany(world => world.Markers.Select(marker => (World:world,Marker:marker)))
                    .Where(row => row.Marker.Id==id && row.Marker.Occurrence==occurrence).ToArray();
                if (selected.Length!=1) throw new InvalidDataException("Missing or duplicate actual observation.");
                var row=selected[0];
                string path=Path.GetFullPath(Path.Combine(recordsFolder.FullName,row.World.Archive));
                string relative=Path.GetRelativePath(recordsFolder.FullName,path);
                if (Path.IsPathFullyQualified(row.World.Archive) || relative!=row.World.Archive ||
                    relative==".." || relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal) ||
                    row.World.Simulation!=Duel.SimulationVersion || row.World.StateVersion!=Duel.StateFormat ||
                    row.World.ScaleRevision!=RidgeScale.Default.PhysicalRevision)
                    throw new InvalidDataException("Stale observation or unsupported scale authority.");
                ScenarioCase.RequireUnlinked(new DirectoryInfo(Path.GetDirectoryName(path)!));
                if ((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                    throw new InvalidDataException("Linked observed recording.");
                var bytes=Read(path,RecordedMatch.FileLimit);
                if (Hash(bytes)!=row.World.ArchiveSha256) throw new InvalidDataException("Changed observed archive.");
                var history=RecordedMatch.Read(bytes);
                var shape=recipe.Shape.GetGenericArguments().Single();
                object outputs=JsonSerializer.Deserialize(row.Marker.Outputs.GetRawText(),shape,Shapes) ??
                    throw new InvalidDataException("Missing typed observed locals.");
                if (!JsonSerializer.SerializeToUtf8Bytes(outputs,shape,Shapes).SequenceEqual(
                    JsonSerializer.SerializeToUtf8Bytes(row.Marker.Outputs,Shapes)))
                    throw new InvalidDataException("Changed typed observed locals.");
                return (row.World,row.Marker,history,outputs);
            }

            internal static void VerifyRawMarker(string id,string directory,string records,int tick,int applied,string? output,
                int? occurrence = null)
            {
                var saved=ReadRawMarker(id,directory,records,occurrence);
                var history=saved.History;
                var marker=saved.Marker;
                if (tick==-1 && applied==-1) { tick=marker.Tick; applied=marker.Applied; }
                if (tick<0 || applied<0 || tick>marker.Tick || applied>marker.Applied)
                    throw new InvalidDataException("Choose a stable cursor at or before the observed marker.");
                var point=history.Timeline.At(tick,applied);
                var forward=history.Timeline.Open(history.Timeline.At(history.StartTick,0));
                forward.Advance(tick,applied);
                var fork=history.Timeline.Open(point).VerifiedGame;
                VerifyEquivalent(id,forward.VerifiedGame,fork);
                forward.Advance(marker.Tick,marker.Applied);
                CheckRawEndpoint(marker,forward.VerifiedGame);
                // The actual retained full history must also remain valid.
                forward.Advance(history.EndTick,history.InputCount);
                if (output!=null)
                {
                    var bytes=history.Window(tick,tick,applied,applied).Encode();
                    // Never use a cursor position from another decoded archive.
                    var decoded=RecordedMatch.Read(bytes);
                    VerifyEquivalent(id,fork,decoded.Timeline.Open(decoded.Timeline.At(tick,0)).VerifiedGame);
                    Save(Path.GetFullPath(output),bytes);
                }
                bool atMarker=tick==marker.Tick && applied==marker.Applied;
                Console.WriteLine($"MARKER_FORK {marker.Key} tick={tick} operation={applied} typedLocals={atMarker} fingerprint={Hash(fork.SaveState())}");
                if (atMarker) Console.WriteLine("MARKER_LOCALS "+JsonSerializer.Serialize(saved.Outputs,saved.Outputs.GetType()));
            }

            // Only promotion materializes a standalone preparation. Raw
            // observations with unsupported semantic edits remain useful
            // replay points but are not ordinary regenerative fixtures.
            internal static void PromoteRawMarker(string id,string directory,string records,string destination)
            {
                var saved=ReadRawMarker(id,directory,records);
                var recipe=ResolveRecipe(id);
                if (saved.World.RequestedDraw is not int draw || recipe.MarkerInputs==null ||
                    saved.World.Operations==null)
                    throw new InvalidDataException("No regenerative opening authority for this marker.");
                var marker=saved.Marker;
                var history=saved.History;
                var live=history.Timeline.Open(history.Timeline.At(history.StartTick,0));
                live.Advance(marker.Tick,marker.Applied);
                CheckRawEndpoint(marker,live.VerifiedGame);
                // Verify the actual whole retained history independently;
                // this one explicit promotion is not the observation hot path.
                var cut=history.Window(history.StartTick,marker.Tick,0,marker.Applied);
                var cutGame=cut.Timeline.Open(cut.Timeline.End).VerifiedGame;
                VerifyEquivalent(id,live.VerifiedGame,cutGame);
                live.Advance(history.EndTick,history.InputCount);
                var operations=saved.World.Operations.Where(op => op.InputIndex<marker.Applied).ToArray();
                var (opening,timeline)=CaptureTimelineInputs(cut,operations,draw);
                if (opening.Solo) throw new InvalidDataException("No supported regenerative solo preparation.");
                object values=recipe.MarkerInputs(opening,timeline,marker.Outputs);
                var outer=current.Value;
                try
                {
                    current.Value=new Scenario(id,"Explicit observed marker promotion",null,true,null);
                    var authored=CreateOpening(opening);
                    timeline.Replay(authored,sameOutputVersion:true);
                    VerifyEquivalent(id,cutGame,authored);
                    var actual=authored.Recording?.Capture() ??
                        throw new InvalidDataException("Missing regenerated preparation recording.");
                    timeline.Verify(actual,sameOutputVersion:true);
                    byte[] bytes=cut.Encode();
                    if (!actual.Encode().SequenceEqual(bytes) || !recipe.AtBoundary(cutGame,values))
                        throw new InvalidDataException("Changed regenerated observed preparation.");
                    string final=Path.GetFullPath(destination);
                    if (Directory.Exists(final) || File.Exists(final) ||
                        Path.GetFileName(Path.TrimEndingDirectorySeparator(final))!=id)
                        throw new IOException("Use a fresh named marker preparation directory.");
                    DirectoryFor(final);
                    var inputs=Details(recipe,values);
                    var expected=Expected(recipe,values);
                    Save(Path.Combine(final,"original.rcm"),bytes);
                    Save(Path.Combine(final,"inputs.json"),inputs);
                    Save(Path.Combine(final,"expected.json"),expected);
                    Save(Path.Combine(final,"source.json"),Source(id,cut,bytes,inputs,expected));
                    Console.WriteLine($"PROMOTED_MARKER {id} tick={marker.Tick} operation={marker.Applied} archive={Hash(bytes)}");
                }
                finally { current.Value=outer; }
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
