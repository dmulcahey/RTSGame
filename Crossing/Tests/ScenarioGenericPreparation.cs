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

            internal static bool WantsPreparationMarker(string id) =>
                comparison.Value?.Captures(id) == true && ResolveRecipe(id).MarkerCapture;

            internal static void MarkPreparation<T>(string id,Duel game,T outputs) where T : class
            {
                if (!WantsPreparationMarker(id) || comparison.Value is not Comparison run ||
                    SemanticSetup.Observation is not SemanticSetup.CaptureScope observer ||
                    ResolveRecipe(id).Shape != typeof(TimelineInputs<T>) ||
                    game.Recording is not MatchRecording recording)
                    throw new InvalidDataException("Unexpected named preparation marker.");
                var captured = CaptureTimeline(game,outputs,observer);
                run.Mark(id,game,captured.Inputs,recording);
            }

            internal static (Duel Game,T Outputs) LoadTimeline<T>(string id,
                Func<(Duel Game,T Outputs)>? original = null) where T : class
            {
                var saved = Load<TimelineInputs<T>>(id,
                    captureAuthor:original == null ? null : () => CaptureTimeline(original));
                return (saved.Game,saved.Inputs.Outputs);
            }

        }
    }
}
