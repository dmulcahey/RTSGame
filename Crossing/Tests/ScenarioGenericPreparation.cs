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

            private static OpeningInputs CaptureOpeningInputs(RecordedMatch cut, string archiveHash,
                RidgeMap ground, Duel game, int requestedDraw)
            {
                // Solo differs from two humans only in seat 1's declared
                // controller. Bind that exact roster, never a mixed or Watch one.
                if (!game.Participants.Paired || !game.Participants.SameAs(RidgeRoster.Pair(
                        game.Participants[0].Faction, game.Participants[1].Faction, game.Solo)) ||
                    game.GuardSpeedMmPerSecond != Duel.GuardProjectileSpeed.Initial ||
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
                    RidgeMap.Version, archiveHash, survey, cut.Seed, ground.Span != 0, ground.CoverCount,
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
                    game.Deployment is not RidgeDeployment deployment || !game.Participants.Paired)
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
                var opening = CaptureOpeningInputs(cut, Hash(cut.Encode()), ground, cursor.VerifiedGame,requestedDraw);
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
                    if (inputs.Opening == null || inputs.Timeline == null || inputs.Outputs == null)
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
                        TimelineValues = (opening,timeline,outputs) => new TimelineInputs<T>(opening,timeline,
                            JsonSerializer.Deserialize<T>(outputs.GetRawText(),Shapes) ??
                                throw new InvalidDataException("Missing typed preparation inputs.")),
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
                            history.Scale.PhysicalRevision,SemanticSetup.Observation?.RequestedDraw(game),operations,marks));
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
                    string indexHash="missing",assertionHash="missing";
                    try
                    {
                        var index=System.Text.Encoding.UTF8.GetBytes(Json(run.Results()));
                        Save(Path.Combine(pending,"markers.json"),index);
                        indexHash=Hash(index);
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
                        var assertions=System.Text.Encoding.UTF8.GetBytes(Json(run.Assertions));
                        Save(Path.Combine(trace,"marker-observation-sequence.json"),assertions);
                        assertionHash=Hash(assertions);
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
                    Console.WriteLine($"CAPTURE_MARKERS {key} observed={Count("accepted")} rejected={Count("rejected")} unreached={Count("unreached")} index={indexHash} assertions={assertionHash}");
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

            // The game state cannot authenticate the test's typed locals or
            // assertion sequence. Bind both to the original worker's result.
            private static ObservedWorld[] ReadRawIndex(string directory,string records,string? owner,out string[] lines)
            {
                var folder=new DirectoryInfo(Path.GetFullPath(directory));
                ScenarioCase.RequireUnlinked(folder);
                string index=Path.Combine(folder.FullName,"markers.json");
                if ((File.GetAttributes(index)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                    throw new InvalidDataException("Linked marker index.");
                var raw=Read(index);
                var home=new DirectoryInfo(Path.GetFullPath(records));
                var trace=new DirectoryInfo(Path.Combine(home.FullName,"preparation-assertions"));
                ScenarioCase.RequireUnlinked(trace);
                string sequence=Path.Combine(trace.FullName,"marker-observation-sequence.json");
                string log=Path.Combine(home.Parent!.FullName,"output.log");
                foreach (var path in new[]{sequence,log})
                    if ((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                        throw new InvalidDataException("Linked marker evidence.");
                lines=File.ReadLines(log).Where(line => line.StartsWith("CAPTURE_MARKERS ",StringComparison.Ordinal) ||
                    line.StartsWith("FAMILY ",StringComparison.Ordinal) || line.StartsWith("MARKER_STATUS ",StringComparison.Ordinal)).ToArray();
                var reports=lines.Where(line => line.StartsWith("CAPTURE_MARKERS ",StringComparison.Ordinal)).ToArray();
                var fields=reports.Length==1 ? reports[0].Split(' ') : Array.Empty<string>();
                if (fields.Length!=7 || owner!=null && fields[1]!=owner ||
                    lines.Count(line => line.StartsWith("FAMILY "+fields[1]+" ",StringComparison.Ordinal))!=1)
                    throw new InvalidDataException("Substituted marker case evidence.");
                if (fields[5]!="index="+Hash(raw) || fields[6]!="assertions="+Hash(Read(sequence)))
                    throw new InvalidDataException("Changed original marker index or assertion sequence.");
                var worlds=JsonSerializer.Deserialize<ObservedWorld[]>(raw) ??
                    throw new InvalidDataException("Missing observation index.");
                if (worlds.Any(world => world==null || world.Markers==null || world.Operations==null ||
                    world.Markers.Any(marker => marker==null)) ||
                    worlds.Select(world => world.Archive).Distinct(StringComparer.Ordinal).Count()!=worlds.Length ||
                    worlds.SelectMany(world => world.Markers).GroupBy(marker => marker.Key,StringComparer.Ordinal).Any(group => group.Count()!=1))
                    throw new InvalidDataException("Duplicate or incomplete observation index.");
                return worlds;
            }

            private static RecordedMatch ReadObservedWorld(ObservedWorld world,string records)
            {
                var recordsFolder=new DirectoryInfo(Path.GetFullPath(records));
                ScenarioCase.RequireUnlinked(recordsFolder);
                string path=Path.GetFullPath(Path.Combine(recordsFolder.FullName,world.Archive));
                string relative=Path.GetRelativePath(recordsFolder.FullName,path);
                if (Path.IsPathFullyQualified(world.Archive) || relative!=world.Archive ||
                    relative==".." || relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal) ||
                    world.Simulation!=Duel.SimulationVersion || world.StateVersion!=Duel.StateFormat ||
                    world.ScaleRevision!=RidgeScale.Default.PhysicalRevision)
                    throw new InvalidDataException("Stale observation or unsupported scale authority.");
                ScenarioCase.RequireUnlinked(new DirectoryInfo(Path.GetDirectoryName(path)!));
                if ((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                    throw new InvalidDataException("Linked observed recording.");
                var bytes=Read(path,RecordedMatch.FileLimit);
                if (Hash(bytes)!=world.ArchiveSha256) throw new InvalidDataException("Changed observed archive.");
                return RecordedMatch.Read(bytes);
            }

            private static object RawOutputs(RawMarker marker)
            {
                var recipe=ResolveRecipe(marker.Id);
                if (!recipe.MarkerCapture) throw new InvalidDataException("Expected a registered observation marker.");
                var shape=recipe.Shape.GetGenericArguments().Single();
                object outputs=JsonSerializer.Deserialize(marker.Outputs.GetRawText(),shape,Shapes) ??
                    throw new InvalidDataException("Missing typed observed locals.");
                if (!JsonSerializer.SerializeToUtf8Bytes(outputs,shape,Shapes).SequenceEqual(
                    JsonSerializer.SerializeToUtf8Bytes(marker.Outputs,Shapes)))
                    throw new InvalidDataException("Changed typed observed locals.");
                return outputs;
            }

            private static (ObservedWorld World,RawMarker Marker,RecordedMatch History,object Outputs)
                ReadRawMarker(string id,string directory,string records,int? occurrence = null)
            {
                var row=ReadRawIndex(directory,records,null,out _).SelectMany(world => world.Markers.Select(marker => (World:world,Marker:marker)))
                    .SingleOrDefault(row => row.Marker.Id==id && row.Marker.Occurrence==occurrence);
                if (row.Marker==null) throw new InvalidDataException("Missing exact actual observation.");
                return (row.World,row.Marker,ReadObservedWorld(row.World,records),RawOutputs(row.Marker));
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

            // A compiler-selected target is a normal recipe only if its
            // exact owning case already names it. Earlier cuts cannot reuse
            // later marker locals: this first mechanical projection supports
            // only an empty DTO, with immutable config rebuilt from the Duel.
            [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
            internal sealed record PromotionSelection(string Site,int? Occurrence,string Recipe,int? Tick,int? Applied);

            internal static PromotionSelection[] ReadPromotionSelection(Stream stream)
            {
                try
                {
                    return JsonSerializer.Deserialize<PromotionSelection[]>(stream,SelectionOptions) ??
                        throw new InvalidDataException("Missing compiler-selected observation promotions.");
                }
                catch (JsonException error)
                {
                    throw new InvalidDataException("Invalid compiler selection.",error);
                }
            }

            private static readonly JsonSerializerOptions SelectionOptions = new()
            {
                AllowDuplicateProperties=false,
                UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
            };
            private sealed record PromotionRequest(RawMarker Marker,string Id,Recipe Recipe,int Tick,int Applied,
                JsonElement Outputs,string Destination);
            private sealed record PromotionCandidate(PromotionRequest Request,OpeningInputs Opening,
                PreparationTimeline Timeline,object Values,RecordedMatch Cut,byte[] Bytes,Comparison.Endpoint State);
            private static void WritePromotion(PromotionCandidate candidate,Duel authored,RecordedMatch actual,byte[] bytes)
            {
                var request=candidate.Request;
                var recipe=request.Recipe;
                var endpoint=Comparison.State(authored,Array.Empty<byte>());
                if (endpoint!=candidate.State || !bytes.SequenceEqual(candidate.Bytes) ||
                    !recipe.AtBoundary(authored,candidate.Values))
                    throw new InvalidDataException("Changed regenerated observed preparation.");
                recipe.VerifyHistory?.Invoke(authored,actual,candidate.Values);
                string final=Path.GetFullPath(request.Destination);
                if (Directory.Exists(final) || File.Exists(final) ||
                    Path.GetFileName(Path.TrimEndingDirectorySeparator(final))!=request.Id)
                    throw new IOException("Use a fresh named marker preparation directory.");
                DirectoryFor(final);
                var inputs=Details(recipe,candidate.Values);
                var expected=Expected(recipe,candidate.Values);
                Save(Path.Combine(final,"original.rcm"),bytes);
                Save(Path.Combine(final,"inputs.json"),inputs);
                Save(Path.Combine(final,"expected.json"),expected);
                Save(Path.Combine(final,"source.json"),Source(request.Id,candidate.Cut,bytes,inputs,expected));
                Console.WriteLine($"PROMOTED_MARKER {request.Marker.Key} recipe={request.Id} tick={request.Tick} operation={request.Applied} archive={Hash(bytes)}");
            }

            private static int PromoteWorld(ObservedWorld world,RecordedMatch history,PromotionRequest[] requests)
            {
                if (world.RequestedDraw is not int draw || history.StartTick!=0 || history.StagedAtStart ||
                    history.InputCount<RidgeCapacity.PairedSeats)
                    throw new InvalidDataException("No regenerative ordinary opening authority for these markers.");
                for (int seat=0;seat<RidgeCapacity.PairedSeats;++seat)
                {
                    var row=history.Input(seat);
                    if (row.Origin!=InputOrigin.Player || row.Seat!=seat || row.Tick!=0 || !row.Accepted ||
                        !row.Order.Same(new Directive(Maneuver.Commit,1)))
                        throw new InvalidDataException("Changed observed paired readiness.");
                }
                var cursor=history.Timeline.Open(history.Timeline.At(0,0));
                var ground=cursor.VerifiedGame.CheckpointTerrain.DepositGround();
                cursor.Advance(0,RidgeCapacity.PairedSeats);
                var opening=CaptureOpeningInputs(history,world.ArchiveSha256,ground,cursor.VerifiedGame,draw);
                // Capture below refuses any cut whose prefix holds a Controller,
                // Decision or Host input, for solo and two humans alike.
                var candidates=new List<PromotionCandidate>();
                var targets=requests.Select(request => (Tick:request.Tick,Applied:request.Applied))
                    .Concat(requests.Select(request => (request.Marker.Tick,request.Marker.Applied)))
                    .Distinct().OrderBy(point => point.Tick).ThenBy(point => point.Applied);
                void Refuse(PromotionRequest request,string reason) =>
                    Console.Error.WriteLine($"PROMOTION_REFUSED {request.Marker.Key} recipe={request.Id}: {reason}");
                foreach (var point in targets)
                {
                    history.Timeline.Check(history.Timeline.At(point.Tick,point.Applied));
                    cursor.Advance(point.Tick,point.Applied);
                    foreach (var marker in requests.Select(request => request.Marker).Distinct()
                        .Where(marker => marker.Tick==point.Tick && marker.Applied==point.Applied))
                        CheckRawEndpoint(marker,cursor.VerifiedGame);
                    var atPoint=requests.Where(request => request.Tick==point.Tick && request.Applied==point.Applied).ToArray();
                    if (atPoint.Length==0) continue;
                    try
                    {
                        var cut=history.PreparedPrefix(cursor);
                        var bytes=cut.Encode();
                        var authority=opening with { CapturedArchiveSha256=Hash(bytes) };
                        var operations=world.Operations.Where(op => op.InputIndex<point.Applied).ToArray();
                        var timeline=PreparationTimeline.Capture(cut,operations);
                        var state=Comparison.State(cursor.VerifiedGame,Array.Empty<byte>());
                        foreach (var request in atPoint)
                        {
                            try
                            {
                                object values=request.Recipe.TimelineValues!(authority,timeline,request.Outputs);
                                if (!request.Recipe.AtBoundary(cursor.VerifiedGame,values))
                                    throw new InvalidDataException("Unexpected compiler-selected preparation boundary.");
                                candidates.Add(new PromotionCandidate(request,authority,timeline,values,cut,bytes,state));
                            }
                            catch (Exception error) when (error is InvalidDataException or ArgumentException or JsonException)
                            { Refuse(request,error.Message); }
                        }
                    }
                    catch (Exception error) when (error is InvalidDataException or ArgumentException or InvalidOperationException)
                    { foreach (var request in atPoint) Refuse(request,error.Message); }
                }
                cursor.Advance(history.EndTick,history.InputCount);
                if (candidates.Count==0) return 0;
                // Every candidate shares this exact opening. Replay the
                // longest supported data timeline once and certify each
                // materialized prefix at its sorted stable cursor.
                var longest=candidates[candidates.Count-1];
                int next=0,accepted=0;
                var outer=current.Value;
                try
                {
                    current.Value=new Scenario("raw-promotion","Explicit observed marker promotion",null,true,null);
                    var authored=CreateOpening(longest.Opening);
                    longest.Timeline.Replay(authored,sameOutputVersion:true,observe:(game,applied) =>
                    {
                        if (next>=candidates.Count || candidates[next].Request.Tick!=game.Tick ||
                            candidates[next].Request.Applied!=applied) return;
                        var actual=game.Recording?.Capture() ??
                            throw new InvalidDataException("Missing regenerated preparation recording.");
                        byte[] bytes=actual.Encode();
                        while (next<candidates.Count && candidates[next].Request.Tick==game.Tick &&
                            candidates[next].Request.Applied==applied)
                        {
                            var candidate=candidates[next++];
                            try { WritePromotion(candidate,game,actual,bytes); ++accepted; }
                            catch (Exception error) when (error is InvalidDataException or IOException or ArgumentException or UnauthorizedAccessException)
                            { Refuse(candidate.Request,error.Message); }
                        }
                    });
                }
                catch (Exception error) when (error is InvalidDataException or ArgumentException or InvalidOperationException)
                { Console.Error.WriteLine("Regenerative timeline stopped: "+error.Message); }
                finally { current.Value=outer; }
                while (next<candidates.Count) Refuse(candidates[next++].Request,"unreached regenerative boundary");
                return accepted;
            }

            // Infrastructure control for the ordinary promotion path. Each
            // history holds one clean cut and one later Controller input. The
            // expected controllers are stated here, not read from the recipe.
            internal static void CheckSoloPreparation(string root)
            {
                const string id="framework-before-admission";
                var recipe=ResolveRecipe(id);
                var expected=new ScenarioHarnessChecks.PreparationFrameworkOutputs(1,2);
                var outputs=JsonSerializer.SerializeToElement(expected,Shapes);
                var outer=current.Value;
                var scope=new Scenario("solo-preparation","Paired and solo promotion control",null,true,null);
                current.Value=scope;
                try
                {
                    foreach (bool solo in new[]{false,true})
                    {
                        var rival=solo ? RidgeController.Computer : RidgeController.Human;
                        var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,solo:solo,
                            survey:RidgeMap.Generate(5139));
                        foreach (int seat in new[]{0,1}) Scenario.Order(game,seat,new Directive(Maneuver.Commit,1));
                        Scenario.Advance(game,3);
                        var requests=new PromotionRequest[2];
                        byte[] original=Array.Empty<byte>();
                        for (int i=0;i<requests.Length;++i)
                        {
                            if (i==0) original=game.Recording!.Capture().Encode();
                            else
                            {
                                // The same submission path that replays recorded AI orders.
                                game.Submit(1,new Directive(Maneuver.Reserve,0,10),InputOrigin.Controller);
                                game.Step();
                            }
                            var state=Comparison.State(game,Array.Empty<byte>());
                            var marker=new RawMarker(id,game.Tick,game.Recording!.InputCount,state.World,
                                state.Knowledge,state.Reports,outputs,0);
                            requests[i]=new PromotionRequest(marker,id,recipe,marker.Tick,marker.Applied,outputs,
                                Path.Combine(root,solo ? "solo" : "paired",i==0 ? "clean" : "controller",id));
                        }
                        var history=game.Recording!.Capture();
                        // The Controller input is the history's only unsupported part.
                        if (history.StartTick!=0 || history.Staged || history.InputCount!=3 ||
                            history.Input(0).Origin!=InputOrigin.Player || history.Input(1).Origin!=InputOrigin.Player ||
                            history.Input(2).Origin!=InputOrigin.Controller || history.Input(2).Seat!=1 ||
                            history.Input(2).Tick!=3 ||
                            !history.Input(2).Order.Same(new Directive(Maneuver.Reserve,0,10)))
                            throw new InvalidOperationException("The control history lost its exact Controller input.");
                        bool refused=false;
                        try { PreparationTimeline.Capture(history,Array.Empty<PreparationOperation>()); }
                        catch (InvalidDataException) { refused=true; }
                        if (!refused) throw new InvalidOperationException("Timeline capture accepted a Controller input.");

                        var world=new ObservedWorld("control",Hash(history.Encode()),Duel.SimulationVersion,
                            history.StateVersion,history.Scale.PhysicalRevision,
                            (game.Deployment as RidgeDeployment)?.RequestedDraw,
                            Array.Empty<PreparationOperation>(),requests.Select(request => request.Marker).ToArray());
                        if (PromoteWorld(world,history,requests)!=1 || !Directory.Exists(requests[0].Destination) ||
                            Directory.Exists(requests[1].Destination))
                            throw new InvalidOperationException($"Wrong promotion result, solo={solo}.");

                        var saved=ReadSaved(id,requests[0].Destination);
                        var inputs=(TimelineInputs<ScenarioHarnessChecks.PreparationFrameworkOutputs>)saved.Values;
                        if (!saved.Bytes.SequenceEqual(original) || inputs.Outputs!=expected ||
                            inputs.Timeline.EndTick!=3 || inputs.Timeline.Applied!=2)
                            throw new InvalidOperationException("Promotion changed the recorded cut or its outputs.");
                        if (inputs.Opening.Solo!=solo || saved.Game.Solo!=solo || !saved.Game.Participants.Paired ||
                            saved.Game.Participants[0].Controller!=RidgeController.Human ||
                            saved.Game.Participants[1].Controller!=rival)
                            throw new InvalidOperationException("Promotion changed a seat's controller.");

                        // Change only the declared roster. The boundary must
                        // refuse it, and so must the archive check on its own.
                        var changed=inputs.Opening with { Solo=!solo };
                        if (!recipe.AtBoundary(saved.Game,inputs) ||
                            recipe.AtBoundary(saved.Game,inputs with { Opening=changed }))
                            throw new InvalidOperationException("The boundary did not bind the exact roster.");
                        var other=CreateOpening(changed);
                        inputs.Timeline.Replay(other,sameOutputVersion:true);
                        var archive=other.Recording!.Capture();
                        // Every command still matches. Only the archive differs.
                        inputs.Timeline.Verify(archive,sameOutputVersion:true);
                        if (Hash(original)!=inputs.Opening.CapturedArchiveSha256 || archive.Encode().SequenceEqual(original))
                            throw new InvalidOperationException("The changed roster did not change the recorded archive.");
                        refused=false;
                        try { recipe.VerifyHistory!(other,archive,inputs); }
                        catch (InvalidDataException) { refused=true; }
                        if (!refused) throw new InvalidOperationException("The archive check accepted a changed roster.");
                    }
                }
                finally
                {
                    current.Value=outer;
                    foreach (var trace in scope.matches) trace.Capture.Dispose();
                }
                Console.WriteLine("PASS paired and solo promotion, exact controllers, changed roster and Controller refusal");
            }

            internal static void PromoteRawMarker(string id,string directory,string records,string destination,
                int? occurrence = null)
            {
                var saved=ReadRawMarker(id,directory,records,occurrence);
                var marker=saved.Marker;
                var request=new PromotionRequest(marker,id,ResolveRecipe(id),marker.Tick,marker.Applied,
                    marker.Outputs,destination);
                if (PromoteWorld(saved.World,saved.History,new[]{request})!=1)
                    throw new InvalidDataException("Observed preparation was not promoted.");
            }

            internal static void PromoteRawGroup(string key,string directory,string records,string selection,string destination)
            {
                var pieces=key.Split('.',2);
                if (pieces.Length!=2 || !Checks.CanRecordCase(pieces[0],pieces[1]))
                    throw new InvalidDataException("Expected the exact original local case owner.");
                var worlds=ReadRawIndex(directory,records,key,out var lines);
                var owners=CatalogueMembers(key);
                using var selectionInput=File.OpenRead(selection);
                var plans=ReadPromotionSelection(selectionInput);
                if (plans.Length==0 || plans.Any(plan => plan==null) ||
                    plans.GroupBy(plan => (plan.Site,plan.Occurrence,plan.Recipe)).Any(group => group.Count()!=1))
                    throw new InvalidDataException("Duplicate or empty compiler promotion selection.");
                string root=Path.GetFullPath(destination);
                if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Use a fresh promotion output.");
                var groups=new Dictionary<ObservedWorld,List<PromotionRequest>>();
                foreach (var plan in plans)
                {
                    var selected=worlds.SelectMany(world => world.Markers.Select(marker => (World:world,Marker:marker)))
                        .SingleOrDefault(row => row.Marker.Id==plan.Site && row.Marker.Occurrence==plan.Occurrence);
                    if (selected.Marker==null) throw new InvalidDataException("Unobserved compiler-selected marker.");
                    var marker=selected.Marker;
                    if (lines.Count(line => line=="MARKER_STATUS "+marker.Key+" accepted")!=1)
                        throw new InvalidDataException("Missing actual accepted marker status.");
                    _=RawOutputs(marker);
                    var recipe=ResolveRecipe(plan.Recipe);
                    bool earlier=plan.Tick.HasValue || plan.Applied.HasValue;
                    int tick=plan.Tick??marker.Tick,applied=plan.Applied??marker.Applied;
                    if (recipe.TimelineValues==null || plan.Tick.HasValue!=plan.Applied.HasValue ||
                        tick<0 || applied<RidgeCapacity.PairedSeats || tick>marker.Tick || applied>marker.Applied ||
                        (plan.Recipe!=plan.Site && (recipe.MarkerCapture || !owners.Contains(plan.Recipe))))
                        throw new InvalidDataException("Missing exact compiler destination authority.");
                    var shape=recipe.Shape.GetGenericArguments().Single();
                    JsonElement outputs=marker.Outputs;
                    if (earlier)
                    {
                        if (plan.Recipe==plan.Site || shape.GetProperties().Length!=0 || shape.GetFields().Length!=0)
                            throw new InvalidDataException("Earlier cut requires a compiler-proven empty live-out projection.");
                        outputs=JsonSerializer.SerializeToElement(new object());
                    }
                    else
                    {
                        object projected=JsonSerializer.Deserialize(outputs.GetRawText(),shape,Shapes) ??
                            throw new InvalidDataException("Missing compiler-selected named locals.");
                        if (!JsonSerializer.SerializeToUtf8Bytes(projected,shape,Shapes).SequenceEqual(
                            JsonSerializer.SerializeToUtf8Bytes(outputs,Shapes)))
                            throw new InvalidDataException("Named cut typed live-out projection changed.");
                    }
                    var request=new PromotionRequest(marker,plan.Recipe,recipe,tick,applied,outputs,
                        Path.Combine(root,marker.Key,plan.Recipe));
                    if (!groups.TryGetValue(selected.World,out var rows))
                        groups.Add(selected.World,rows=new List<PromotionRequest>());
                    rows.Add(request);
                }
                DirectoryFor(root);
                int accepted=0;
                foreach (var group in groups)
                {
                    try { accepted+=PromoteWorld(group.Key,ReadObservedWorld(group.Key,records),group.Value.ToArray()); }
                    catch (Exception error) when (error is InvalidDataException or IOException or ArgumentException or InvalidOperationException)
                    {
                        foreach (var request in group.Value)
                            Console.Error.WriteLine($"PROMOTION_REFUSED {request.Marker.Key} recipe={request.Id}: {error.Message}");
                    }
                }
                Console.WriteLine($"PROMOTION_SETTLED {key} accepted={accepted} requested={plans.Length}");
                if (accepted!=plans.Length) throw new InvalidDataException("Some observed preparations were not promoted.");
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
                Func<(Duel Game,T Outputs)>? original = null, bool startGameplay = true) where T : class
            {
                var saved = Load<TimelineInputs<T>>(id, startGameplay,
                    captureAuthor:original == null ? null : () => CaptureTimeline(original));
                // A later named marker in an already loaded data-backed
                // world inherits that exact verified semantic journal.
                if (SemanticSetup.Observation is SemanticSetup.CaptureScope observer &&
                    comparison.Value?.ShouldAuthor(id) != true)
                    observer.Seed(saved.Game,saved.Inputs.Opening.RequestedDraw,
                        saved.Inputs.Timeline.Steps.OfType<FixturePreparation>()
                        .Select(step => step.Operation).ToArray());
                return (saved.Game,saved.Inputs.Outputs);
            }

        }
    }
}
