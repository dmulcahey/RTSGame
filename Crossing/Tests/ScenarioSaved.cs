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
                string Boundary, Func<Duel, object, bool> AtBoundary, Func<object,int> HistoryInputs,
                Action<Duel, RecordedMatch, object>? VerifyHistory, Func<RidgeScaleSnapshot>? Scale, bool CaptureTimeline = false);
            private static Recipe Define<T>(Func<(Duel Game, T Values)> author,
                string boundary, Func<Duel, T, bool> atBoundary, int? historyInputs = null,
                Action<Duel, RecordedMatch>? verifyHistory = null, Func<RidgeScaleSnapshot>? scale = null,
                Func<T,int>? historyCursor = null, Action<Duel, RecordedMatch, T>? verifyTypedHistory = null) where T : class
            {
                // An initial shot or a held simulation step can be a required
                // prefix even when no commands were submitted.
                // Real controller histories have variable-length command streams.
                // Bind their tracked input cursor, cut and independent history checks together.
                if (historyInputs < 0 || (historyInputs.HasValue && historyCursor != null) ||
                    (verifyHistory != null && verifyTypedHistory != null) ||
                    (historyInputs.HasValue || historyCursor != null) != (verifyHistory != null || verifyTypedHistory != null))
                    throw new ArgumentException("A recorded prefix needs both its input count and its independent checks.");
                Action<Duel, RecordedMatch, object>? verify = verifyTypedHistory != null
                    ? (game, cut, values) => verifyTypedHistory(game, cut, (T)values)
                    : verifyHistory == null ? null : (game, cut, _) => verifyHistory(game, cut);
                return new Recipe(typeof(T), () => { var pair = author(); return (pair.Game, pair.Values); },
                    boundary, (game, values) => atBoundary(game, (T)values),
                    values => historyCursor == null ? historyInputs ?? 0 : historyCursor((T)values), verify, scale);
            }

            private sealed record PreparationInputs();

            private static Recipe DefinePreparation(Func<Duel> author, string boundary,
                Func<Duel, bool> atBoundary, int? historyInputs = null,
                Action<Duel, RecordedMatch>? verifyHistory = null) =>
                Define(() => (author(), new PreparationInputs()), boundary,
                    (game, _) => atBoundary(game), historyInputs, verifyHistory);

            internal static Duel LoadPreparation(string id, bool startGameplay = true) =>
                Load<PreparationInputs>(id, startGameplay).Game;

            // The original capture owns its realized private authority. An
            // ordinary paired opening can be regenerated from data alone;
            // no case-specific gameplay setup or opaque staged edits are needed.
            private sealed record OpeningInputs(int Format, int Simulation, int State, int RulesVersion,
                int MapVersion, string CapturedArchiveSha256, string Survey, int? Seed, bool Compact,
                int CoverCount, string Blueprint, int[] Rules, Side West, Side East, bool Solo,
                int RequestedDraw, int AssignedDraw, bool FreePlacement, StoredDeposit[] Deposits, int[] ReadySeats);

            private static Recipe DefineOpening(string id, string boundary, Func<Duel, bool> atBoundary) =>
                Define(() =>
                {
                    var inputs = ReadPreparation<OpeningInputs>(id);
                    return (AuthorOpening(inputs), inputs);
                }, boundary,
                    (game, inputs) => atBoundary(game) && AtOpening(game, inputs),
                    historyInputs:RidgeCapacity.PairedSeats, verifyHistory:DuelChecks.VerifyPairedReadyHistory);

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

            internal static Duel LoadOpening(string id) => Load<OpeningInputs>(id).Game;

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

            private static Duel AuthorOpening(OpeningInputs inputs)
            {
                var game = CreateOpening(inputs);
                foreach (int seat in inputs.ReadySeats)
                    if (!game.Apply(seat, new Directive(Maneuver.Commit, 1)))
                        throw new InvalidDataException("Opening readiness was refused.");
                if (game.Deployment is not RidgeDeployment deployment ||
                    deployment.RequestedDraw != inputs.RequestedDraw || game.StartDraw != inputs.AssignedDraw)
                    throw new InvalidDataException("Changed assigned or requested opening draw.");
                return game;
            }

            private static bool AtOpening(Duel game, OpeningInputs inputs) =>
                game.Tick == 0 && !game.StagedSource && AtOpeningAuthority(game, inputs);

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

            // Migrate an already verified original synthetic recording. Its
            // opening terrain and ready commands are the input, not a new draw.
            // The requested draw is explicit original author data, not guessed
            // from the archive's assigned pad.
            internal static void ExportOpeningInputs(string id, int requestedDraw, string output)
            {
                if (!Known(id)) throw new InvalidDataException("Unknown opening recipe.");
                string directory = Path.Combine("Tests", "Fixtures", "Situations", id);
                var folder = new DirectoryInfo(Path.GetFullPath(directory));
                ScenarioCase.RequireUnlinked(folder);
                var leaves = new[] { "expected.json", "inputs.json", "original.rcm", "source.json" };
                var files = folder.GetFileSystemInfos();
                if (files.Any(f => (f.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) ||
                    !leaves.SequenceEqual(files.Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal)))
                    throw new InvalidDataException("Incomplete original opening recipe.");
                byte[] Leaf(string name, int limit = 1 << 20) => Read(Path.Combine(directory, name), limit);
                var bytes = Leaf("original.rcm", RecordedMatch.FileLimit);
                var cut = RecordedMatch.Read(bytes, RidgeScale.Default, out var terrain);
                if (!Leaf("source.json").SequenceEqual(Source(id, cut, bytes, Leaf("inputs.json"), Leaf("expected.json"))))
                    throw new InvalidDataException("Changed original opening companion or archive.");
                if (cut.StartTick != 0 || cut.EndTick != 0 || cut.Staged)
                    throw new InvalidDataException("Original recording is not an ordinary zero-tick opening.");
                var cursor = cut.Timeline.Open(cut.Timeline.At(0, 0), terrain);
                // The cold paired reader can defer terrain reconstruction.
                // The production cursor restores the exact opening authority
                // before consuming either recorded readiness command.
                var ground = cursor.VerifiedGame.CheckpointTerrain.DepositGround();
                cursor.Advance(0, cut.InputCount);
                var game = cursor.VerifiedGame;
                DuelChecks.VerifyPairedReadyHistory(game, cut);
                var inputs = CaptureOpeningInputs(cut, bytes, ground, game, requestedDraw);
                // Prove this data reconstructs the exact old cut before writing.
                var authored = AuthorOpening(inputs);
                VerifyEquivalent(id, game, authored);
                Save(Path.GetFullPath(output), JsonSerializer.SerializeToUtf8Bytes(inputs, Shapes));
            }

            [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
            private sealed record TimelineInputs<T>(OpeningInputs Opening, PreparationTimeline Timeline, T Outputs) where T : class;

            // The temporary author is the exact original prefix. Its first real
            // execution produces the final canonical recipe; no second draw,
            // provisional shape, metadata rewrite or family-specific replay.
            private static Recipe DefineTimeline<T>(string id, string boundary, Func<Duel,T,bool>? atBoundary = null,
                Func<(Duel Game,T Outputs)>? original = null) where T : class =>
                Define<TimelineInputs<T>>(() =>
                {
                    if (original != null)
                    {
                        using var semantic = SemanticSetup.BeginCapture();
                        var (game, outputs) = original();
                        if (game.Recording is not MatchRecording recording ||
                            game.Deployment is not RidgeDeployment deployment || game.Solo)
                            throw new InvalidDataException("Unsupported original timeline opening.");
                        var operations = semantic.Finish(game, terminalFixture:false);
                        var cut = recording.Capture();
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
                    }) with { CaptureTimeline = original != null };

            internal static (Duel Game,T Outputs) LoadTimeline<T>(string id) where T : class
            {
                var saved = Load<TimelineInputs<T>>(id);
                return (saved.Game,saved.Inputs.Outputs);
            }

            // The original staged ProjectRoad has only scalar identity outputs.
            // Its operation data is an independent semantic regeneration recipe,
            // not an opaque checkpoint replacement.
            [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
            private sealed record ProjectRoadTimelineInputs(OpeningInputs Opening, int CommissionSeat,
                int AdvanceTicks, DuelChecks.ProjectRoadCaptureInputs Capture);

            private const string ProjectRoadBoundary = "Paid project commission and legally placed road before first tested order";

            private static Recipe DefineProjectRoadCapture(int seat, Hull kind, bool fog = false) =>
                Define(() => DuelChecks.AuthorProjectRoad(seat, kind, fog), ProjectRoadBoundary,
                    (game, inputs) => DuelChecks.AtProjectRoadCut(game, inputs, seat, kind, fog),
                    historyCursor:inputs => inputs.Applied,
                    verifyTypedHistory:(game, cut, inputs) => DuelChecks.VerifyProjectRoadHistory(game, cut, inputs, seat, kind, fog));

            private static bool SameOutputVersion(OpeningInputs opening) =>
                opening.Simulation == Duel.SimulationVersion && opening.State == Duel.StateFormat;

            private static Recipe DefineProjectRoadTimeline(string id, int seat, Hull kind, bool fog = false) =>
                Define(() =>
                {
                    var inputs = ReadPreparation<ProjectRoadTimelineInputs>(id);
                    return (AuthorProjectRoadTimeline(inputs), inputs);
                }, ProjectRoadBoundary,
                    (game, inputs) => inputs.Opening != null && inputs.Capture != null &&
                        inputs.CommissionSeat == seat && inputs.AdvanceTicks == game.Tick &&
                        AtOpeningAuthority(game, inputs.Opening) &&
                        DuelChecks.AtProjectRoadCut(game, inputs.Capture, seat, kind, fog),
                    historyCursor:inputs => inputs.Capture.Applied,
                    verifyTypedHistory:(game, cut, inputs) =>
                        DuelChecks.VerifyProjectRoadHistory(game, cut, inputs.Capture, seat, kind, fog,
                            SameOutputVersion(inputs.Opening)));

            internal static (Duel Game, int Unit, int Near, int Far, int Lot) LoadProjectRoad(string id)
            {
                Duel game;
                DuelChecks.ProjectRoadValues values;
                if (ResolveRecipe(id).Shape == typeof(DuelChecks.ProjectRoadCaptureInputs))
                {
                    var captured = Load<DuelChecks.ProjectRoadCaptureInputs>(id);
                    game = captured.Game;
                    values = captured.Inputs.Values;
                }
                else
                {
                    var saved = Load<ProjectRoadTimelineInputs>(id);
                    game = saved.Game;
                    values = saved.Inputs.Capture.Values;
                }
                return (game, values.Unit, values.Near, values.Far, values.Lot);
            }

            private static Duel AuthorProjectRoadTimeline(ProjectRoadTimelineInputs inputs)
            {
                if (inputs.Opening == null || inputs.Opening.Solo || inputs.Capture == null ||
                    inputs.Capture.Operations == null || (uint)inputs.CommissionSeat >= RidgeCapacity.PairedSeats)
                    throw new InvalidDataException("Unsupported ProjectRoad timeline.");
                var game = AuthorOpening(inputs.Opening);
                if (inputs.AdvanceTicks != game.Config.WorksSeat)
                    throw new InvalidDataException("Changed project commissioning duration.");
                Scenario.Order(game, inputs.CommissionSeat, new Directive(Maneuver.Found, 0, (int)WorksAction.Commission));
                Scenario.Advance(game, inputs.AdvanceTicks);
                if (!game.View(inputs.CommissionSeat).HomeWorks.Online)
                    throw new InvalidDataException("Paid project commissioning did not complete.");
                foreach (var operation in inputs.Capture.Operations)
                    SemanticSetup.ReplayFixture(game, operation, SameOutputVersion(inputs.Opening));
                return game;
            }

            // Export only from an independently checked provisional capture of
            // the original assertion-bearing case. The original journal is the
            // proof source, never a restore shortcut in the new data author.
            internal static bool CanExportProjectRoadInputs(string id) =>
                Recipes.TryGetValue(id, out var recipe) && recipe.Shape == typeof(DuelChecks.ProjectRoadCaptureInputs);

            internal static void ExportProjectRoadInputs(string id, int requestedDraw, string output)
            {
                if (ResolveRecipe(id).Shape != typeof(DuelChecks.ProjectRoadCaptureInputs))
                    throw new InvalidDataException("Expected a provisional ProjectRoad capture.");
                string directory = Path.Combine("Tests", "Fixtures", "Situations", id);
                var saved = ReadSaved(id, directory);
                if (saved.Values is not DuelChecks.ProjectRoadCaptureInputs capture)
                    throw new InvalidDataException("Missing ProjectRoad semantic capture.");
                var cut = saved.Cut;
                var cursor = cut.Timeline.Open(cut.Timeline.At(0, 0));
                var ground = cursor.VerifiedGame.CheckpointTerrain.DepositGround();
                cursor.Advance(0, RidgeCapacity.PairedSeats);
                var opening = CaptureOpeningInputs(cut, saved.Bytes, ground, cursor.VerifiedGame, requestedDraw);
                cursor.Advance(cut.EndTick, cut.InputCount);
                VerifyEquivalent(id, saved.Game, cursor.VerifiedGame);
                int seat = cut.Input(RidgeCapacity.PairedSeats).Seat;
                var inputs = new ProjectRoadTimelineInputs(opening, seat, cut.EndTick, capture);
                var outer = current.Value;
                var scope = new Scenario(id, $"Tools/scenario.sh fixture timeline-input {id}", null, true, null);
                current.Value = scope;
                try
                {
                    var authored = AuthorProjectRoadTimeline(inputs);
                    VerifyEquivalent(id, saved.Game, authored);
                    var history = authored.Recording?.Capture() ??
                        throw new InvalidDataException("Missing data-authored ProjectRoad recording.");
                    if (!history.Encode().SequenceEqual(saved.Bytes))
                        throw new InvalidDataException("Changed semantic ProjectRoad source history.");
                    scope.Finish(publish:false);
                    Save(Path.GetFullPath(output), JsonSerializer.SerializeToUtf8Bytes(inputs, Shapes));
                }
                finally
                {
                    current.Value = outer;
                    foreach (var trace in scope.matches) trace.Capture.Dispose();
                }
            }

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
                foreach (var (id, interval, tick) in new[] {
                    ("timeline-ready", 2, 1), ("timeline-sparse", DuelChecks.SparseTimelineGap, DuelChecks.SparseTimelineGap),
                    ("timeline-retained", 1, 1) })
                    recipes.Add(id, Define(() => DuelChecks.AuthorTimeline(interval, tick),
                        "After four Ready orders with the complete natural review history",
                        (game, values) => DuelChecks.AtTimelineCut(game, values, interval, tick),
                        historyInputs:4, verifyHistory:(_, cut) =>
                        {
                            if (!DuelChecks.AtTimelineHistory(cut, interval, tick))
                                throw new InvalidDataException("Changed timeline readiness or checkpoint cadence.");
                        }));
                foreach (string mode in new[] { "normal", "wide-base", "slow-guard" })
                    recipes.Add($"controller-history-{mode}", Define(() => DuelChecks.AuthorControllerHistory(mode),
                        "Original controller history through its first scheduled checkpoint",
                        (d, x) => DuelChecks.AtControllerHistoryCut(d, x, mode),
                        verifyHistory: (d, tape) => DuelChecks.VerifyControllerHistoryPrefix(d, tape, mode),
                        scale: () => DuelChecks.ControllerHistoryScale(mode), historyCursor: x => x.Applied));
                foreach (string mode in new[] { "watch", "solo", "compact", "held-out" })
                    recipes.Add($"match-state-{mode}", Define(() => DuelChecks.AuthorMatchStateContinuation(mode),
                        "Played match through all six checkpoint and continuation cursors",
                        (d, x) => DuelChecks.AtMatchStateContinuationCut(d, x, mode),
                        verifyHistory: DuelChecks.VerifyMatchStateContinuationHistory, historyCursor: x => x.Commands));
                recipes.Add("packet-deposit-projection", Define(PacketChangeChecks.AuthorDepositProjection,
                    "Before projecting private deposits to the observer", PacketChangeChecks.AtDepositProjectionCut));
                recipes.Add("packet-production", Define(PacketChangeChecks.AuthorProduction,
                    "Before paying for production", PacketChangeChecks.AtProductionCut));
                recipes.Add("packet-queued-march", Define(PacketChangeChecks.AuthorQueuedMarch,
                    "Before the first queued March", PacketChangeChecks.AtQueuedMarchCut));
                recipes.Add("packet-combat", Define(PacketChangeChecks.AuthorCombat,
                    "After the two holds and the fixture placement, before attack", PacketChangeChecks.AtCombatCut,
                    historyInputs:RidgeCapacity.Participants + 3, verifyHistory:(_, cut) =>
                    {
                        if (!PacketChangeChecks.AtCombatHistory(cut))
                            throw new InvalidDataException("Changed deployment, Hold orders or staged Patrol encounter.");
                    }));
                foreach (bool compact in new[] { false, true })
                {
                    recipes.Add(DuelChecks.CarryingExitRecipe(compact),
                        Define(() => DuelChecks.AuthorCarryingExits(compact),
                            "Both seats Ready before two paid Scout tickets",
                            (d,x) => DuelChecks.AtCarryingExitCut(d,x,compact), historyInputs:2,
                            verifyHistory:DuelChecks.VerifyCarryingExitHistory));
                    recipes.Add(DuelChecks.CarryingLeadRecipe(compact),
                        Define(() => DuelChecks.AuthorCarryingLeads(compact),
                            "First existing Lead at its ordered deck approach before the first March",
                            (d,x) => DuelChecks.AtCarryingLeadCut(d,x,compact), historyInputs:3,
                            verifyHistory:DuelChecks.VerifyCarryingLeadHistory));
                }
                foreach (bool compact in new[] { false, true })
                foreach (bool full in new[] { false, true })
                    recipes.Add($"carrying-throughput-{(compact ? "compact" : "wide")}-{(full ? "full" : "offered")}",
                        Define(() => DuelChecks.AuthorCarryingThroughput(compact, full),
                            "After the first paid Scout release and before the open or parked branch",
                            (d,x) => DuelChecks.AtCarryingThroughputCut(d, x, compact, full)));
                foreach (bool fast in new[] { false, true })
                foreach (int seat in new[] { 0, 1 })
                    recipes.Add($"faction-denial-{(fast ? "fast" : "normal")}-{seat}",
                        Define(() => DuelChecks.AuthorFactionDenial(fast, seat),
                            "Paid deck and staged spotters before either Watch controller decides",
                            (d,x) => DuelChecks.AtFactionDenialCut(d, x, fast, seat), historyInputs:8,
                            verifyHistory:(d,cut) => DuelChecks.VerifyFactionDenialHistory(d, cut, fast, seat)));
                foreach (int seat in new[] { 0, 1 })
                {
                    foreach (int branch in new[] { 1, 2 })
                        recipes.Add($"doctrine-funded-{seat}-{branch}",
                            Define(() => DuelChecks.AuthorDoctrineProgression(seat, branch),
                                "Paid depot, veteran worker and delivered rare before research",
                                (d, x) => DuelChecks.AtDoctrineProgressionCut(d, x, seat, branch),
                                verifyHistory:DuelChecks.VerifyDoctrineProgressionHistory, historyCursor:x => x.Applied));
                    foreach (var (id, faction) in new[] { ("far", Side.FarShore), ("custodians", Side.Custodians) })
                        recipes.Add($"live-opening-{seat}-{id}", Define(() => DuelChecks.AuthorLiveOpening(seat, faction),
                            "After the first controller commission and authorized cancellation, with an unseen rival",
                            (d, x) => DuelChecks.AtLiveOpeningCut(d, x, seat, faction),
                            verifyHistory:(d, cut) => DuelChecks.VerifyLiveOpeningHistory(d, cut, seat),
                            historyCursor:x => x.Applied));
                    recipes.Add($"field-project-{seat}", Define(() => DuelChecks.AuthorFieldProject(seat),
                        "Paired field-project opening before readiness and civic commission",
                        (d, x) => DuelChecks.AtFieldProjectCut(d, x, seat)));
                    recipes.Add($"action-query-courier-{seat}", Define(() => DuelChecks.AuthorCourierQuery(seat),
                        "Ready before buying the courier's ammunition pack", (d,x) => DuelChecks.AtCourierQueryCut(d, x, seat)));
                    foreach (bool far in new[] { false, true })
                        recipes.Add($"power-cut-{(far ? "kiln" : "clinic")}-{seat}",
                            Define(() => DuelChecks.AuthorPowerCut(seat, far),
                                "Ready with the occupied lot before buying the first doctrine",
                                (d, x) => DuelChecks.AtPowerCut(d, x, seat, far), historyInputs:4,
                                verifyHistory:(d, cut) => DuelChecks.VerifyPowerCutHistory(d, cut, seat, far)));
                    foreach (var kind in new[] { Hull.Procession, Hull.Mover })
                        recipes.Add($"bay-traffic-{seat}-{(kind == Hull.Procession ? "procession" : "mover")}",
                            Define(() => DuelChecks.AuthorBayTraffic(seat, kind),
                                "Commissioned convoy yard before the paid bay ticket",
                                (d, x) => DuelChecks.AtBayTrafficCut(d, x, seat, kind), historyInputs:4,
                                verifyHistory:DuelChecks.VerifyBayTrafficHistory));
                    foreach (bool compact in new[] { false, true })
                        recipes.Add($"shore-dispatch-{(compact ? "compact" : "wide")}-{seat}",
                            Define(() => DuelChecks.AuthorShoreDispatch(compact, seat), "Before the selected worker orders a shore lot",
                                (d, x) => x.Seat == seat && x.Compact == compact && x.Seed == (compact ? 615 : 68231) &&
                                    d.Tick == 1 + seat && x.Tick == d.Tick && d.AllActiveSeatsReady));
                    recipes.Add($"scout-approach-{seat}", Define(() => DuelChecks.AuthorScoutRecon(seat),
                        "After original bridge deployment and stock survey before the first scout decision",
                        (d, x) => x.Seat == seat && DuelChecks.AtScoutReconCut(d, x), historyInputs:0,
                        verifyHistory:(d, cut) => VerifyDepositHistory(d, cut, $"scout-approach-{seat}",
                            $"RIDGE_ROLES.DuelChecks.ScoutOrders.Approaches.{seat}")));
                    recipes.Add($"scout-legacy-{seat}", Define(() => DuelChecks.AuthorScoutLegacy(seat),
                        "Dated depot memory after surveying only the original nearby goals",
                        (d, x) => x.Seat == seat && d.Tick == x.Tick));
                    recipes.Add($"scout-defended-{seat}", Define(() => DuelChecks.AuthorScoutDefended(seat),
                        "Before a visible guard contests the preferred crossing", (d,x) => DuelChecks.AtScoutDefendedCut(d, x, seat)));
                    recipes.Add($"scout-landing-{seat}", Define(() => DuelChecks.AuthorScoutLanding(seat),
                        "Before the Hall refit", (d, x) => x.Seat == seat && d.Tick == x.Tick));
                    recipes.Add($"scout-priority-{seat}", Define(() => DuelChecks.AuthorScoutPriority(seat),
                        "Before competing depots", (d, x) => x.Seat == seat && d.Tick == x.Tick));
                    recipes.Add($"scout-{seat}", Define(() => DuelChecks.AuthorScout(seat),
                        "Dated depot memory before planning", (d, x) => x.Seat == seat && d.Tick == x.Tick));
                }
                foreach (bool reverse in new[] { false, true })
                foreach (int seat in new[] { 0, 1 })
                    recipes.Add(DuelChecks.WorksRecoveryRecipe(reverse, seat),
                        Define(() => DuelChecks.AuthorWorksRecovery(reverse, seat),
                            "Ready with original depot and concealed heavy before the recovery orders",
                            (d, x) => DuelChecks.AtWorksRecoveryCut(d, x, reverse, seat),
                            historyInputs:4, verifyHistory:DuelChecks.VerifyWorksRecoveryHistory));
                recipes.Add("standing-yard-paid", Define(DuelChecks.AuthorStandingYard,
                    "Paid occupied yard before standing recruitment and unsafe delivery",
                    DuelChecks.AtStandingYardCut, historyInputs:3, verifyHistory:DuelChecks.VerifyStandingYardHistory));
                foreach (bool reversed in new[] { false, true })
                    recipes.Add(reversed ? "standing-threat-reversed" : "standing-threat-assigned",
                        Define(() => DuelChecks.AuthorStandingObserver(reversed),
                            "Private standing observer before the surveyed threat",
                            (d, x) => DuelChecks.AtStandingObserverCut(d, x, reversed),
                            historyInputs:3, verifyHistory:DuelChecks.VerifyStandingFixtureHistory));
                recipes.Add("standing-defence", Define(DuelChecks.AuthorStandingDefence,
                    "Standing defence before the first threat",
                    DuelChecks.AtStandingDefenceCut, historyInputs:2, verifyHistory:DuelChecks.VerifyPairedReadyHistory));
                recipes.Add("standing-unknown-carrier", Define(DuelChecks.AuthorStandingUnknownCarrier,
                    "Commissioned kiln before carrier disclosure",
                    DuelChecks.AtStandingUnknownCarrierCut, historyInputs:3, verifyHistory:DuelChecks.VerifyStandingCarrierHistory));
                recipes.Add("standing-service-reserve", Define(DuelChecks.AuthorStandingServiceReserve,
                    "Service reserve before the private repair request",
                    DuelChecks.AtStandingServiceReserveCut, historyInputs:3, verifyHistory:DuelChecks.VerifyStandingFixtureHistory));

                foreach (var (id, seat, mode) in DuelChecks.FieldAngleRecipes())
                    recipes.Add(id, Define(() => DuelChecks.AuthorFieldAngle(seat, mode),
                        "Original occupied FieldAngles geometry before the first public order",
                        (d, x) => DuelChecks.AtFieldAngleCut(d, x, seat, mode),
                        historyInputs:4, verifyHistory:DuelChecks.VerifyFieldAngleHistory));
                foreach (string family in new[] { "paid-field-production", "paid-shelter-production",
                    "site-origin-and-witness", "paired-live-127", "paired-live-128", "paired-held-rows",
                    "explicit-live-rows", "explicit-mixed-rows", "seat-seven-recovery",
                    "team-settlement", "retired-site-and-clinic" })
                {
                    int sites = family switch { "paired-live-127" => 127, "paired-live-128" => 128, _ => 0 };
                    recipes.Add("roster-wire-" + family, Define(() => DuelChecks.AuthorRosterWire(family, sites),
                        "Occupied roster before paid claims or reported sites",
                        (d, x) => DuelChecks.AtRosterWireCut(d, x, family, sites),
                        scale:() => DuelChecks.RosterWireFixtureScale(family, sites)));
                }
                foreach (bool paired in new[] { false, true })
                    recipes.Add(paired ? "roster-wire-paired-settlement" : "roster-wire-stalled-draw",
                        Define(() => DuelChecks.AuthorRosterWireEnding(paired),
                            "After both player commitments, before testing settlement",
                            (d, x) => DuelChecks.AtRosterWireEndingCut(d, x, paired),
                            historyInputs:RidgeCapacity.PairedSeats, verifyHistory:DuelChecks.VerifyRosterWireEndingHistory));
                foreach (string id in DuelChecks.RosterCombatSituations)
                    recipes.Add(id, Define(() => DuelChecks.AuthorRosterCombat(id),
                        "Before the first combat or field outcome", (d,x) => DuelChecks.AtRosterCombatCut(d,x,id)));
                recipes.Add("capacity-labs", Define(DuelChecks.AuthorCapacityLabs,
                    "Four idle depots before the first competing research orders", DuelChecks.AtCapacityLabsCut,
                    historyInputs:3, verifyHistory:DuelChecks.VerifyCapacityLabsHistory));
                recipes.Add("cargo-projection-solo", Define(() => DuelChecks.AuthorCargoProjection(true),
                    "Solo after the first wreck, before cargo orders",
                    (d, x) => x.Solo && DuelChecks.AtCargoProjectionCut(d, x),
                    historyInputs:0, verifyHistory:DuelChecks.VerifyCargoHistory));
                recipes.Add("cargo-projection-guests", Define(() => DuelChecks.AuthorCargoProjection(false),
                    "Paired after the first wreck, before guest transfers",
                    (d, x) => !x.Solo && DuelChecks.AtCargoProjectionCut(d, x),
                    historyInputs:0, verifyHistory:DuelChecks.VerifyCargoHistory));
                foreach (int sample in Enumerable.Range(0, DuelChecks.FixedSalvageCount))
                    recipes.Add($"cargo-projection-fixed-{sample}", Define(() => DuelChecks.AuthorFixedSalvage(sample),
                        "Before ordering the worker to recover the wreck",
                        (d, x) => x.Sample == sample && DuelChecks.AtFixedSalvageCut(d, x)));
                recipes.Add("due-field-orders", Define(DuelChecks.AuthorDueFieldOrders,
                    "Deployed builder and passenger before the paid orders", DuelChecks.AtDueFieldOrdersCut,
                    historyInputs:4, verifyHistory:DuelChecks.VerifyDueFieldHistory));
                foreach (int seat in Enumerable.Range(0, RidgeCapacity.PairedSeats))
                    recipes.Add($"due-standing-producers-{seat}", Define(() => DuelChecks.AuthorDueStandingProducers(seat),
                        "Two idle producers before ordering a shared production goal",
                        (d, x) => DuelChecks.AtDueStandingProducersCut(d, x, seat)));
                recipes.Add("due-idle-roster", Define(DuelChecks.AuthorDueIdleRoster,
                    "Idle indexed roster before comparing scheduled and scanned work", DuelChecks.AtDueIdleRosterCut));
                recipes.Add("due-paid-work", Define(DuelChecks.AuthorDuePaidWork,
                    "Charged unit before the paid work transition", DuelChecks.AtDuePaidWorkCut));
                foreach (bool packed in new[] { false, true })
                    recipes.Add(packed ? "due-tail-packed" : "due-tail-ready", Define(() => DuelChecks.AuthorDueTail(packed),
                        "Legal roster before isolated casualty and stale entry controls",
                        (d, x) => DuelChecks.AtDueTailCut(d, x, packed)));
                recipes.Add("prerequisite-study-quote", Define(DuelChecks.AuthorPrerequisiteStudy,
                    "Ready with an idle depot before any study quote", DuelChecks.AtPrerequisiteStudyCut,
                    historyInputs:3, verifyHistory:DuelChecks.VerifyPrerequisiteStudyHistory));
                recipes.Add("prerequisite-assembly-bay", Define(DuelChecks.AuthorPrerequisiteAssembly,
                    "Commissioned powered assembly bay before any purchase", DuelChecks.AtPrerequisiteAssemblyCut,
                    historyInputs:4, verifyHistory:DuelChecks.VerifyPrerequisiteAssemblyHistory));
                foreach (var (id, same, sign) in new[] { ("roster-ai-focus-same-positive", true, 1),
                    ("roster-ai-focus-same-negative", true, -1), ("roster-ai-focus-other-positive", false, 1) })
                    recipes.Add(id, Define(() => DuelChecks.AuthorRosterAiFocus(same, sign),
                        "Guard before the controller chooses a visible enemy among friendly and hidden units",
                        (d, x) => DuelChecks.AtRosterAiFocusCut(d, x, same, sign)));
                recipes.Add("harvest-sight-survey", Define(DuelChecks.AuthorHarvestSightSurvey,
                    "Dense reserve before the first live pose and injected survey failure",
                    DuelChecks.AtHarvestSightSurveyCut));
                foreach (bool fog in new[] { false, true })
                    recipes.Add(fog ? "harvest-sight-fog" : "harvest-sight-open",
                        Define(() => DuelChecks.AuthorHarvestSightGather(fog),
                            "Ready harvest crew before the first Gather",
                            (d, x) => x.Fog == fog && DuelChecks.AtHarvestSightGatherCut(d, x)));
                recipes.Add("frontier-receiving-traffic", Define(DuelChecks.AuthorFrontierReceivingTraffic,
                    "Loaded worker with disclosed gun before Gather and matched parked-worker alternatives",
                    DuelChecks.AtFrontierReceivingTrafficCut));
                recipes.Add("harvest-pickup-recovery", Define(DuelChecks.AuthorPortablePickupRecovery,
                    "Ordinary Gather has claimed the first face before the matched blockage retry",
                    DuelChecks.AtPortablePickupRecoveryCut, historyInputs:6,
                    verifyHistory:DuelChecks.VerifyPortablePickupRecoveryHistory));
                recipes.Add("harvest-pickup-choice", Define(DuelChecks.AuthorHarvestPickupChoice,
                    "Occupied pickup with one obstructed approach before direct or standing Gather",
                    DuelChecks.AtHarvestPickupChoiceCut, scale:DuelChecks.HarvestPickupChoiceScale));
                recipes.Add("harvest-distant-supply", Define(DuelChecks.AuthorHarvestDistantSupply,
                    "Before the observer reaches the fitted distant alloy source",
                    DuelChecks.AtHarvestDistantSupplyCut));
                foreach (bool concentrated in new[] { false, true })
                    recipes.Add(concentrated ? "harvest-rare-single" : "harvest-rare-split",
                        Define(() => DuelChecks.AuthorHarvestRareCrew(concentrated),
                            "Fitted rare crew and depot before the observer reports the source",
                            (d, x) => DuelChecks.AtHarvestRareCrewCut(d, x, concentrated)));
                recipes.Add("harvest-recorded-supply", Define(DuelChecks.AuthorHarvestRecordedSupply,
                    "Commissioned receivers and paid Thimble before loading", DuelChecks.AtHarvestRecordedSupplyCut,
                    historyInputs:5, verifyHistory:DuelChecks.VerifyHarvestRecordedSupplyHistory));
                recipes.Add("harvest-paid-depot", Define(DuelChecks.AuthorHarvestPaidDepot,
                    "Ready before builder reservation and depot order", DuelChecks.AtHarvestPaidDepotCut,
                    historyInputs:2, verifyHistory:DuelChecks.VerifyHarvestPaidDepotHistory));
                recipes.Add("harvest-construction-opening", Define(DuelChecks.AuthorHarvestConstructionOpening,
                    "Ready before testing alternate construction lots and crews", DuelChecks.AtHarvestConstructionOpeningCut,
                    historyInputs:2, verifyHistory:DuelChecks.VerifyHarvestConstructionOpeningHistory));
                recipes.Add("roster-tools-four-seat", Define(() => DuelChecks.AuthorRosterTools(paired:false),
                    "Four player commitments and the original applied-cursor tape",
                    (d, x) => DuelChecks.AtRosterToolsCut(d, x, paired:false),
                    historyInputs:4, verifyHistory:DuelChecks.VerifyRosterToolsHistory));
                recipes.Add("roster-tools-paired", Define(() => DuelChecks.AuthorRosterTools(paired:true),
                    "Uncommitted paired tape before the unsupported controller selection",
                    (d, x) => DuelChecks.AtRosterToolsCut(d, x, paired:true),
                    historyInputs:0, verifyHistory:DuelChecks.VerifyRosterToolsHistory));
                recipes.Add("paired-final", Define(DuelChecks.AuthorPairedFinal,
                    "Ready paired game at tick 1 before either seat concedes", DuelChecks.AtPairedFinalCut));
                recipes.Add("roster-team-shared-formation", Define(DuelChecks.AuthorSharedFormation,
                    "Occupied allied Worker group before the first shared March", DuelChecks.AtSharedFormationCut));
                recipes.Add("roster-team-delegated-orders", Define(DuelChecks.AuthorDelegatedOrders,
                    "Two deployed Patrols before delegated Attack and queue boundary", DuelChecks.AtDelegatedOrdersCut));
                recipes.Add("industrial-mine-worker", Define(DuelChecks.AuthorIndustrialMineWorker,
                    "Committed worker at witnessed inland ore before measurement or extraction", DuelChecks.AtIndustrialMineWorkerCut,
                    historyInputs:3, verifyHistory:DuelChecks.VerifyIndustrialMineWorkerHistory));
                foreach (string id in DuelChecks.IndustrialCollectorSituations)
                    recipes.Add(id, Define(() => DuelChecks.AuthorIndustrialCollector(id),
                        "Surveyed mine and paid trained collector before the first extraction order",
                        (d, x) => DuelChecks.AtIndustrialCollectorCut(d, x, id),
                        historyInputs: DuelChecks.IndustrialCollectorHistoryCount(id),
                        verifyHistory: (d, cut) => DuelChecks.VerifyIndustrialCollectorHistory(d, cut, id)));
                recipes.Add("industrial-standing-thimble", Define(() => DuelChecks.AuthorIndustrialLate(rare:false),
                    "Certified Thimble before surveying alloy, after the prior rare deliveries",
                    (d,x) => DuelChecks.AtIndustrialLateCut(d,x,rare:false)));
                recipes.Add("industrial-lethal-arrival", Define(() => DuelChecks.AuthorIndustrialLate(rare:true),
                    "Sluice loaded for its last approach to the surviving yard before hostile orders",
                    (d,x) => DuelChecks.AtIndustrialLateCut(d,x,rare:true)));
                recipes.Add("industrial-east-standing-reroute", Define(DuelChecks.AuthorEastIndustrialReroute,
                    "Loaded east Thimble before destruction of its assigned paid receiver", DuelChecks.AtEastIndustrialRerouteCut));
                recipes.Add("industrial-east-lethal-arrival", Define(() => DuelChecks.AuthorIndustrialLate(rare:true, seat:1),
                    "East Sluice loaded for its last approach to the surviving yard before hostile orders",
                    (d,x) => DuelChecks.AtIndustrialLateCut(d,x,rare:true, seat:1)));
                recipes.Add("combat-wire-thimble-service", Define(DuelChecks.AuthorCombatWireThimbleService,
                    "Damaged Thimble at a cold workshop entrance before Repair", DuelChecks.AtCombatWireThimbleServiceCut));
                recipes.Add("combat-wire-transit-ready", Define(DuelChecks.AuthorCombatWireTransit,
                    "Both seats Ready on the same fog-off transit survey before any publication",
                    DuelChecks.AtCombatWireTransitCut, historyInputs: 2, verifyHistory: DuelChecks.VerifyCombatWireTransitHistory));
                recipes.Add("service-event-age", Define(DuelChecks.AuthorServiceEventAge,
                    "Private service notification before its first aging tick", DuelChecks.AtServiceEventAgeCut));
                recipes.Add("sight-survey-saturation", Define(DuelChecks.AuthorSurveySaturation,
                    "Dense march before live Admin optics reduction", DuelChecks.AtSurveySaturationCut,
                    historyInputs:DuelChecks.SurveySaturationHistoryInputs, verifyHistory:DuelChecks.VerifySurveySaturationHistory));
                recipes.Add("sight-survey-clearing", Define(DuelChecks.AuthorSurveyClearing,
                    "Both seats Ready before matched patrol staging at an uncleared grove", DuelChecks.AtSurveyClearingCut,
                    historyInputs:RidgeCapacity.PairedSeats, verifyHistory:DuelChecks.VerifySurveyClearingHistory));
                recipes.Add("sight-volley-gap", Define(DuelChecks.AuthorSightVolley,
                    "Staged repair volley before its first launch with the original service order", DuelChecks.AtSightVolleyCut,
                    historyInputs:2, verifyHistory:DuelChecks.VerifySightVolleyHistory));
                foreach (bool shared in new[] { false, true })
                    foreach (bool reversed in new[] { false, true })
                        recipes.Add($"roster-ai-income-{(shared ? "shared" : "independent")}-{(reversed ? "reversed" : "assigned")}",
                            Define(() => DuelChecks.AuthorRosterAiIncome(shared, reversed),
                                "Occupied survey before any opening controller decision",
                                (d, x) => DuelChecks.AtRosterAiIncomeCut(d, x, shared, reversed)));
                foreach (string mode in new[] { "solo", "mixed", "conflict" })
                    recipes.Add($"roster-ai-ready-{mode}", Define(() => DuelChecks.AuthorRosterAiReadiness(mode),
                        "Before the first Ready controller decision", (d, x) => DuelChecks.AtRosterAiReadinessCut(d, x, mode)));
                recipes.Add("shared-route-marching-field", Define(DuelChecks.AuthorSharedMarchingField,
                    "Unready spread formation before adversarial column setup", DuelChecks.AtSharedMarchingFieldCut));
                recipes.Add("shared-route-recorded-scout-march", Define(DuelChecks.AuthorRecordedScoutMarch,
                    "Two paid Scout sweeps before the first watched live planning decision", DuelChecks.AtRecordedScoutMarchCut));
                recipes.Add("shared-route-bridge-march", Define(DuelChecks.AuthorBridgeMarch,
                    "Both Patrols and the unseen worker at their reached pursuit starts", DuelChecks.AtBridgeMarchCut));
                recipes.Add("shared-route-shore-rain", Define(DuelChecks.AuthorShoreRain,
                    "Crews at dock site and bridge before placing the dock", DuelChecks.AtShoreRainCut));
                recipes.Add("shared-route-prepared-march", Define(DuelChecks.AuthorPreparedMarch,
                    "Fitted workers before prepared orders and scoped speed changes", DuelChecks.AtPreparedMarchCut));
                recipes.Add("shared-route-paid-scout-approaches", Define(DuelChecks.AuthorPaidScoutApproaches,
                    "Both paid Scouts released through their production doors before March", DuelChecks.AtPaidScoutApproachesCut));
                foreach (var (seats, count, crossfire) in new[] {
                    (2, 383, false), (2, 384, false), (8, 95, false), (8, 96, false),
                    (2, 768, false), (2, 384, true) })
                    recipes.Add(DuelChecks.SparseCombatRecipe(seats, count, crossfire),
                        Define(() => DuelChecks.AuthorSparseCombat(seats, count, crossfire),
                            "Committed movement roster before sparse combat changes and volley",
                            (d, x) => DuelChecks.AtSparseCombatCut(d, x, seats, count, crossfire)));
                foreach (var kind in new[] { "point", "elevated-standard", "elevated-short", "elevated-flat",
                        "pending", "roster", "allied", "scout" })
                    recipes.Add("engagement-ready-" + kind, Define(() => DuelChecks.AuthorEngagementStart(kind),
                        "Fresh roster before the selected engagement", (d, x) => DuelChecks.AtEngagementStartCut(d, x, kind)));
                foreach (int seat in new[] { 0, 1 })
                    recipes.Add($"retake-recovery-{seat}",
                        Define(() => DuelChecks.AuthorRecoverySelection(seat),
                            "Housed worker and observed wreck before reserving bridge escrow",
                            (d,x) => DuelChecks.AtRecoverySelectionCut(d, x, seat), historyInputs:9,
                            verifyHistory:(d,cut) => DuelChecks.VerifyRecoverySelectionHistory(d, cut, seat)));
                foreach (int seat in new[] { 0, 1 })
                    recipes.Add($"retake-contest-{seat}", Define(() => DuelChecks.AuthorRetakeContest(seat),
                        "Lethal Patrol wreck before private opposing recovery orders",
                        (d, x) => DuelChecks.AtRetakeContestCut(d, x, seat), historyInputs: 8,
                        verifyHistory: (d, cut) => DuelChecks.VerifyRetakeContestHistory(d, cut, seat)));
                recipes.Add("retake-strip-race", Define(DuelChecks.AuthorRetakeStripRace,
                    "Lethal Patrol wreck before competing local strip and assembly orders",
                    DuelChecks.AtRetakeStripRaceCut, historyInputs: 8, verifyHistory: DuelChecks.VerifyRetakeStripRaceHistory));
                foreach (int seat in new[] { 0, 1 })
                    recipes.Add(seat == 0 ? "last-refit-first" : "last-refit-second",
                        Define(() => DuelChecks.AuthorLastRefit(seat),
                            "Recovery attached with one service tick left before workshop loss",
                            (d, x) => DuelChecks.AtLastRefitCut(d, x, seat),
                            verifyHistory: DuelChecks.VerifyLastRefitHistory, historyCursor: x => x.Commands));
                recipes.Add("recording-watch-prefix", Define(DuelChecks.AuthorRecordingWatchPrefix,
                    "Real Watch history through its tick-3505 checkpoint", DuelChecks.AtRecordingWatchPrefix,
                    historyCursor:x => x.Applied, verifyHistory:DuelChecks.VerifyRecordingWatchPrefixHistory));
                recipes.Add("combat-archive-projectile-flight",
                    Define(DuelChecks.AuthorProjectileFlightArchive,
                        "Quiet minimum-speed Watch before staging archive flight grammar",
                        DuelChecks.AtProjectileFlightArchiveCut, historyInputs:2,
                        verifyHistory:DuelChecks.VerifyProjectileFlightArchiveHistory));
                foreach (bool mixed in new[] { false, true })
                    recipes.Add($"roster-controllers-{(mixed ? "mixed-eight" : "eight-ai")}",
                        Define(() => DuelChecks.AuthorRosterControllers(mixed),
                            "Before any human Ready or autonomous controller decision",
                            (d, x) => DuelChecks.AtRosterControllersCut(d, x, mixed), historyInputs:0,
                            verifyHistory:DuelChecks.VerifyRosterControllersHistory));
                foreach (string mode in new[] { "yard", "guard", "bots", "mixed" })
                    recipes.Add($"roster-ai-opening-{mode}", Define(() => DuelChecks.AuthorRosterAiOpening(mode),
                        "Before fresh opening orders or decisions", (d, x) => DuelChecks.AtRosterAiOpeningCut(d, x, mode),
                        scale:() => DuelChecks.RosterAiOpeningScale(mode)));
                recipes.Add("shared-route-owned-delivery", Define(SharedRouteChecks.AuthorOwnedRoute,
                    "Admitted matching home before route staging, March and storage leasing", SharedRouteChecks.AtOwnedRouteCut));
                recipes.Add("sight-shot-approach", Define(DuelChecks.AuthorSightShot,
                    "Both Guards on the surveyed deck outside mutual sight before the first-contact march",
                    DuelChecks.AtSightShotCut, historyInputs:6, verifyHistory:DuelChecks.VerifySightShotHistory));
                recipes.Add("shelter-report-procession", Define(DuelChecks.AuthorShelterProcession,
                    "Staged Procession before opening its workshop and the first boarding attempt", DuelChecks.AtShelterProcessionCut));
                recipes.Add("shelter-report-hq", Define(DuelChecks.AuthorShelterHq,
                    "Damaged Worker at the open HQ door before requesting shelter", DuelChecks.AtShelterHqCut));
                recipes.Add("shelter-report-roster", Define(DuelChecks.AuthorShelterReportRoster,
                    "All eight Watch seats committed before detached shelter reports", DuelChecks.AtShelterReportRosterCut));
                recipes.Add("actor-state-freight", Define(DuelChecks.AuthorActorStateFreight,
                    "Commissioned Mover and both cranes before packing the deployed Radiator", DuelChecks.AtActorStateFreightCut));
                foreach (int bank in new[] { 0, 1 })
                {
                    recipes.Add($"tactical-target-broadside-{bank}", Define(() => DuelChecks.AuthorTacticalBroadside(bank),
                        "Matched parked broadside and guard before pursuit",
                        (d, x) => DuelChecks.AtTacticalBroadsideCut(d, x, bank), historyInputs: 4,
                        verifyHistory: DuelChecks.VerifyTacticalTargetHistory));
                    foreach (var kind in new[] { Hull.Procession, Hull.Hall })
                        recipes.Add($"tactical-target-sweep-{bank}-{kind.ToString().ToLowerInvariant()}",
                            Define(() => DuelChecks.AuthorTacticalSweep(bank, kind),
                                "Legal Eccentric firing face before automatic approach",
                                (d, x) => DuelChecks.AtTacticalSweepCut(d, x, bank, kind), historyInputs: 4,
                                verifyHistory: DuelChecks.VerifyTacticalTargetHistory));
                }
                recipes.Add("actor-state-bunks", Define(DuelChecks.AuthorActorStateBunks,
                    "Full inland HQ before exact capacity and smaller-rule refusal", DuelChecks.AtActorStateBunksCut));
                recipes.Add("actor-state-ferry", Define(DuelChecks.AuthorActorStateFerry,
                    "Legal Heavy on the ferry ramp before invalid-capacity refusal and live sinking", DuelChecks.AtActorStateFerryCut));
                recipes.Add("actor-state-land-admission", Define(DuelChecks.AuthorActorStateLandAdmission,
                    "Loaded Worker sheltered before hostile reference refusals, evacuation and a paid HQ ticket", DuelChecks.AtActorStateLandAdmissionCut));
                recipes.Add("actor-state-snapshot-fields", Define(DuelChecks.AuthorSnapshotFieldState,
                    "Paid Heavy released before Stop, facing and private reserve changes", DuelChecks.AtSnapshotFieldCut));
                foreach (var (id, bank, kind, mode, margin, historyInputs) in DuelChecks.TacticalTargetBoundaryRecipes())
                    recipes.Add(id, Define(() => DuelChecks.AuthorTacticalTargetBoundary(bank, kind, mode, margin),
                        "Ready firing positions before the first tactical command",
                        (d, x) => DuelChecks.AtTacticalTargetBoundaryCut(d, x, bank, kind, mode, margin),
                        historyInputs: historyInputs, verifyHistory: DuelChecks.VerifyTacticalTargetBoundaryHistory));
                recipes.Add("engagement-order-batches-pursuit", Define(DuelChecks.AuthorOrderBatchesPursuit,
                    "Verified crossfire opening after all tick-1 inputs and before the first live step",
                    DuelChecks.AtOrderBatchesPursuitCut));
                recipes.Add("engagement-order-batches", Define(DuelChecks.AuthorOrderBatches,
                    "Staged AI crossfire through launch, casualty and reacquisition with both opening cursors",
                    DuelChecks.AtOrderBatchesCut, historyInputs:413, verifyHistory:DuelChecks.VerifyOrderBatchesHistory));
                recipes.Add("shared-route-berth-orders", Define(DuelChecks.AuthorBerthOrders,
                    "Ready loaded Skimmer before ordered berth claims", DuelChecks.AtBerthOrdersCut));
                recipes.Add("shared-route-movement-profiles", Define(DuelChecks.AuthorMovementProfiles,
                    "Two issued Patrol marches before personal and rule speed edits", DuelChecks.AtMovementProfilesCut,
                    historyInputs:DuelChecks.MovementProfilesPrefixInputs, verifyHistory:DuelChecks.VerifyMovementProfilesPrefix));
                recipes.Add("shared-route-watch-fields", Define(DuelChecks.AuthorWatchFields,
                    "Fitted occupied Watch worker rank before the temporary private route obstruction", DuelChecks.AtWatchFieldsCut));
                recipes.Add("shared-route-disconnected-demand", Define(Duel.AuthorDisconnectedDemand,
                    "Admitted opening before closing the route for one group", Duel.AtDisconnectedDemandCut));
                recipes.Add("shared-route-owned-skimmer", Define(DuelChecks.AuthorOwnedSkimmerRoute,
                    "Ready loaded Skimmer before route storage checks", DuelChecks.AtOwnedSkimmerRouteCut));
                recipes.Add("sight-independent", Define(DuelChecks.AuthorIndependentSight,
                    "Reserve staged before knowledge measurement", DuelChecks.AtIndependentSightCut));
                recipes.Add("sight-stationary", Define(DuelChecks.AuthorStationarySight,
                    "Dense sight-sharing roster before the eye nudge", DuelChecks.AtStationarySightCut));
                recipes.Add("sight-remapped", Define(DuelChecks.AuthorRemappedSight,
                    "Audience roster before rank retirement", DuelChecks.AtRemappedSightCut));
                recipes.Add("sight-dense", Define(DuelChecks.AuthorDenseSight,
                    "Unilateral sight roster before point changes", DuelChecks.AtDenseSightCut));
                foreach (var (id, sparse, variant) in DuelChecks.MatchedSightRecipes())
                    recipes.Add(id, Define(() => DuelChecks.AuthorMatchedSight(sparse, variant),
                        "Matched sight roster before the first observed movement",
                        (d, x) => DuelChecks.AtMatchedSightCut(d, x, sparse, variant)));
                foreach (bool compact in new[] { false, true })
                foreach (bool reversed in new[] { false, true })
                    recipes.Add(DuelChecks.HarvestSitingRecipe(compact,reversed),
                        Define(() => DuelChecks.AuthorHarvestSiting(compact,reversed),
                            "After both controller commitments and the first Watch tick, before gathering and raid",
                            (d,x) => DuelChecks.AtHarvestSitingCut(d,x,compact,reversed),
                            historyInputs:RidgeCapacity.PairedSeats,verifyHistory:DuelChecks.VerifyHarvestSitingHistory));
                recipes.Add("harvest-reservation-orders", Define(DuelChecks.AuthorHarvestReservationOrders,
                    "Ready indexed roster and fitted full yard before the first Gather order",
                    DuelChecks.AtHarvestReservationOrdersCut));
                recipes.Add("harvest-paid-bridge-retry", Define(DuelChecks.AuthorHarvestBridgeRetry,
                    "Ready engineer fitted on the skew bridge approach before its first paid order",
                    DuelChecks.AtHarvestBridgeRetryCut, historyInputs:RidgeCapacity.PairedSeats+1,
                    verifyHistory:DuelChecks.VerifyHarvestBridgeRetryHistory));
                recipes.Add("harvest-reservation-opening", Define(DuelChecks.AuthorHarvestReservationOpening,
                    "Both ready on the accepted occupied reservation opening before adverse controls",
                    DuelChecks.AtHarvestReservationOpeningCut, historyInputs:RidgeCapacity.PairedSeats,
                    verifyHistory:DuelChecks.VerifyHarvestReservationOpeningHistory));
                foreach (int seat in new[] { 0, 1 })
                {
                    recipes.Add($"ending-facade-{seat}", Define(() => DuelChecks.AuthorEndingFacade(seat),
                        "Adjacent fitted clinic lots before the live shore shot and no-fire ending",
                        (d, x) => DuelChecks.AtEndingFacade(d, x, seat),
                        historyInputs:3, verifyHistory:DuelChecks.VerifyEndingStartHistory));
                    foreach (string mode in new[] { "coast", "paid-surveyor", "reserve-surveyor", "isolated-cutter",
                        "guns-tower", "guns-short", "guns-compact", "pier-20000", "pier-24000", "pier-denied", "pier-hidden",
                        "launch", "study-short", "study-paid", "salvage", "watch-ready" })
                        recipes.Add($"ending-{mode}-{seat}", Define(() => DuelChecks.AuthorEndingStart(seat, mode),
                            "Last coast after paired readiness and exhaustion, before the final order",
                            (d, x) => DuelChecks.AtEndingStart(d, x, seat, mode),
                            historyInputs:3, verifyHistory:DuelChecks.VerifyEndingStartHistory,
                            scale:() => DuelChecks.EndingStartScale(seat, mode)));
                }
                foreach (bool compact in new[] { false, true })
                foreach (int seat in new[] { 0, 1 })
                    recipes.Add($"trail-north-convoy-{(compact ? "compact" : "wide")}-{seat}",
                        Define(() => DuelChecks.AuthorNorthConvoy(compact,seat),
                            "Loaded crew and fitted escort before paying for three crossings",
                            (d,x) => DuelChecks.AtNorthConvoyCut(d,x,compact,seat),
                            historyInputs:4, verifyHistory:DuelChecks.VerifyNorthConvoyHistory));

                foreach (int seat in new[] { 0, 1 })
                foreach (int side in new[] { -1, 1 })
                    recipes.Add($"trail-crew-through-{seat}-{(side<0 ? "west" : "east")}",
                        Define(() => DuelChecks.AuthorCrewThrough(seat,side),
                            "Commissioned home and occupied escort lane before paid-cargo motion",
                            (d,x) => DuelChecks.AtCrewThroughCut(d,x,seat,side),
                            historyInputs:6, verifyHistory:DuelChecks.VerifyCrewThroughHistory));

                foreach (int owner in new[] { 0, 1 })
                foreach (bool canted in new[] { false, true })
                    recipes.Add(DuelChecks.FlightDockApproachRecipe(owner,canted),
                        Define(() => DuelChecks.AuthorFlightDockApproach(owner,canted),
                            "Occupied stock Guard and Dock before first pursuit order",
                            (d,x) => DuelChecks.AtFlightDockApproachCut(d,x,owner,canted),
                            historyInputs:5, verifyHistory:DuelChecks.VerifyFlightDockApproachHistory));
                foreach (bool resized in new[] { false, true })
                foreach (bool brace in new[] { true, false })
                    recipes.Add(DuelChecks.FlightPostureRecipe(resized,brace),
                        Define(() => DuelChecks.AuthorFlightPosture(resized,brace),
                            "Fitted Patrols before public deploy and pack",
                            (d,x) => DuelChecks.AtFlightPostureCut(d,x,resized,brace),
                            historyInputs:brace ? 5 : 8, verifyHistory:(d,cut) => DuelChecks.VerifyFlightPostureHistory(d,cut,brace),
                            scale:() => DuelChecks.FlightContactScale(resized)));

                foreach (bool miss in new[] { false, true })
                    recipes.Add(miss ? "ending-guard-miss" : "ending-guard-hit",
                        Define(() => DuelChecks.AuthorEndingGuard(miss),
                            "Last Guard encounter before the final attack order",
                            (d,x) => DuelChecks.AtEndingGuard(d,x,miss),
                            historyInputs:5, verifyHistory:DuelChecks.VerifyEndingGuardHistory));
                foreach (int seat in new[] { 0, 1 })
                    recipes.Add($"ending-delivery-{seat}", Define(() => DuelChecks.AuthorEndingDelivery(seat),
                        "A fitted Dock and Skimmer before gathering the last shoal fragment",
                        (d,x) => DuelChecks.AtEndingDelivery(d,x,seat),
                        historyInputs:6, verifyHistory:DuelChecks.VerifyEndingDeliveryHistory));

                foreach (bool clear in new[] { false, true })
                    recipes.Add($"ending-last-watch-{(clear ? "clear" : "dawn")}",
                        Define(() => DuelChecks.AuthorLastWatch(clear),
                            "Paired tower observation before the first night or clear tick",
                            (d,x) => DuelChecks.AtLastWatchCut(d,x,clear)));

                foreach (int seat in new[] { 0, 1 })
                    recipes.Add($"ending-recovery-{seat}", Define(() => DuelChecks.AuthorRecoveryEdges(seat),
                        "After paired readiness and the last yard and fragment, before grid and paid orders",
                        (d,x) => DuelChecks.AtRecoveryEdgesCut(d,x,seat),
                        historyInputs:3, verifyHistory:DuelChecks.VerifyRecoveryEdgesHistory));

                foreach (int seat in new[] { 0, 1 })
                foreach (string mode in new[] { "simultaneous", "one-short", "complete" })
                    recipes.Add($"ending-terminal-volley-{seat}-{mode}",
                        Define(() => DuelChecks.AuthorTerminalVolley(seat,mode),
                            "After the exact paid construction lead when present, before the first last-site attack",
                            (d,x) => DuelChecks.AtTerminalVolleyCut(d,x,seat,mode),
                            historyInputs:mode=="simultaneous" ? 3 : 5,
                            verifyHistory:(d,cut) => DuelChecks.VerifyTerminalVolleyHistory(d,cut,seat,mode)));
                recipes.Add("standing-service-opening", DefineOpening("standing-service-opening",
                    "Standard paired standing service opening after both Ready commands",
                    d => d.Tick==0 && !d.StagedSource && !d.Solo && d.AllActiveSeatsReady &&
                        d.Config.Equals(RidgeConfig.Standard) && d.SourceSeed==RidgeMap.Reference.SourceSeed &&
                        d.Participants.SameAs(RidgeRoster.Pair(Side.FarShore,Side.Custodians,false))));
                recipes.Add("ridge-production-opening", DefineOpening("ridge-production-opening",
                    "Original paired production opening after both Ready commands",
                    d => d.Tick==0 && !d.StagedSource && !d.Solo && d.AllActiveSeatsReady &&
                        d.Config.StartAlloy==800 && d.Config.TrainPercent==50 && d.Config.CostPercent==150 && d.Config.QueueLimit==2 &&
                        d.CheckpointTerrain.SameSurvey(RidgeMap.Reference) && d.CheckpointTerrain.HasPrivateDeposits &&
                        d.Participants.SameAs(RidgeRoster.Pair(Side.FarShore,Side.Custodians,false))));
                recipes.Add("project-road-procession-0", DefineProjectRoadTimeline("project-road-procession-0",0,Hull.Procession));
                recipes.Add("project-road-concourse-check-1", DefineProjectRoadTimeline("project-road-concourse-check-1",1,Hull.Procession));
                recipes.Add("project-road-partial-lift-check-0", DefineProjectRoadTimeline("project-road-partial-lift-check-0",0,Hull.Mover));
                recipes.Add("project-road-partial-lift-check-1", DefineProjectRoadTimeline("project-road-partial-lift-check-1",1,Hull.Mover));
                recipes.Add("project-road-return-trip-check-0", DefineProjectRoadTimeline("project-road-return-trip-check-0",0,Hull.Mover));
                recipes.Add("project-road-return-trip-check-1", DefineProjectRoadTimeline("project-road-return-trip-check-1",1,Hull.Mover));
                recipes.Add("project-road-freight-loss-check-0", DefineProjectRoadTimeline("project-road-freight-loss-check-0",0,Hull.Mover,fog:true));
                recipes.Add("project-road-freight-loss-check-1", DefineProjectRoadTimeline("project-road-freight-loss-check-1",1,Hull.Mover,fog:true));
                recipes.Add("project-road-local-recovery-check-0", DefineProjectRoadTimeline("project-road-local-recovery-check-0",0,Hull.Mover));
                recipes.Add("project-road-local-recovery-check-1", DefineProjectRoadTimeline("project-road-local-recovery-check-1",1,Hull.Mover));
                recipes.Add("project-road-blocked-landing-check-0", DefineProjectRoadTimeline("project-road-blocked-landing-check-0",0,Hull.Mover));
                recipes.Add("project-road-blocked-landing-check-1", DefineProjectRoadTimeline("project-road-blocked-landing-check-1",1,Hull.Mover));
                recipes.Add("project-road-relocated-survey-check-0", DefineProjectRoadTimeline("project-road-relocated-survey-check-0",0,Hull.Mover,fog:true));
                recipes.Add("project-road-relocated-survey-check-1", DefineProjectRoadTimeline("project-road-relocated-survey-check-1",1,Hull.Mover,fog:true));
                recipes.Add("standing-interactions-guard-sight-0", DefineTimeline<DuelChecks.GuardSightOutputs>("standing-interactions-guard-sight-0",
                    "Placed guard and rival before the first tested step", (game, values) => DuelChecks.AtGuardSightCut(game, values, 0)));
                recipes.Add("tactical-scout-report-0", DefineTimeline<global::Crossing.DuelChecks.ScoutReportOutputs>("tactical-scout-report-0",
                    "Before first original tested order/assertion"));
                recipes.Add("tactical-scout-report-1", DefineTimeline<global::Crossing.DuelChecks.ScoutReportOutputs>("tactical-scout-report-1",
                    "Before first original tested order/assertion"));
                recipes.Add("tactical-walking-crest-0", DefineTimeline<global::Crossing.DuelChecks.WalkingCrestOutputs>("tactical-walking-crest-0",
                    "Before first original tested order/assertion"));
                recipes.Add("tactical-walking-crest-1", DefineTimeline<global::Crossing.DuelChecks.WalkingCrestOutputs>("tactical-walking-crest-1",
                    "Before first original tested order/assertion"));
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

            private sealed record StoredDeposit(int Id, int X, int Y, ushort YieldCode);
            private sealed record RecordedDeposits(int Version, string Origin, string Case, int Seed,
                string SurveyStamp, string DepositRowsSha256, StoredDeposit[] Rows);

            // A seed fixes the public survey, not its authority-only deposit draw.
            // Reapply the recorded rows through the same validator as a restored world.
            internal static RidgeMap DepositSurvey(RidgeMap survey, string group, string owner) =>
                DepositSurvey(survey, group, owner, out _);

            internal static RidgeMap DepositSurvey(RidgeMap survey, string group, string owner, out JsonElement evidence)
            {
                var folder = new DirectoryInfo(Path.GetFullPath(Path.Combine("Tests", "Fixtures", "Scenarios", group)));
                ScenarioCase.RequireUnlinked(folder);
                var file = new FileInfo(Path.Combine(folder.FullName, "deposits.json"));
                if ((file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new InvalidDataException("Linked scenario geology.");
                byte[] data = ScenarioFiles.Read(file.FullName, 1 << 20);
                var source = JsonSerializer.Deserialize<RecordedDeposits>(data);
                if (source is not { Version: 1, Origin: "simulator-generated", Rows: not null } ||
                    source.Case != owner || survey.SourceSeed != source.Seed ||
                    survey.SurveyStamp.ToString("X16") != source.SurveyStamp || source.Rows.Length != survey.SiteTotal)
                    throw new InvalidDataException("Recorded geology belongs to a different scenario or survey.");
                using var rows = new MemoryStream();
                using (var writer = new BinaryWriter(rows, Encoding.UTF8, leaveOpen: true))
                    foreach (var row in source.Rows)
                    {
                        writer.Write(row.Id);
                        writer.Write(row.X);
                        writer.Write(row.Y);
                        writer.Write((int)row.YieldCode);
                    }
                if (!string.Equals(Hash(rows.ToArray()), source.DepositRowsSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Changed recorded deposit rows.");
                using var document = JsonDocument.Parse(data);
                evidence = document.RootElement.Clone();
                return survey.WithDeposits(source.Rows.Select(p => (p.Id, p.X, p.Y)).ToArray(), host: true,
                    yields: source.Rows.Select(p => p.YieldCode).ToArray());
            }

            // Bind the recipe's private rows to the verified authority. A valid
            // sibling draw can share the public survey and a fresh row checksum.
            private static void VerifyDepositHistory(Duel game, RecordedMatch cut, string group, string owner)
            {
                // The rows belong to the pre-deployment survey. Ready then grades the occupied ground.
                var origin = DepositSurvey(RidgeMap.Reference, group, owner, out var evidence);
                bool Matches(string key, string expected) =>
                    evidence.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String &&
                    string.Equals(item.GetString(), expected, StringComparison.OrdinalIgnoreCase);
                if (!evidence.TryGetProperty("Source", out var source) ||
                    source.ValueKind != JsonValueKind.String ||
                    source.GetString() != $"Tests/Fixtures/Situations/{group}/original.rcm" ||
                    !Matches("HistorySha256", Hash(cut.Encode())) ||
                    !Matches("CheckpointSha256", cut.FinalFingerprint) ||
                    !origin.SameDeposits(game.TestPhysicalDeposits))
                    throw new InvalidDataException($"Recorded private survey disagrees with {group}.");
            }

            internal static bool Known(string id) => Recipes.ContainsKey(id);
            private static Recipe ResolveRecipe(string id) => Recipes.TryGetValue(id, out var recipe) ?
                recipe : throw new InvalidDataException($"Unknown saved situation {id}.");
            private static readonly JsonSerializerOptions Shapes = new JsonSerializerOptions
                { IncludeFields = true, WriteIndented = true };
            private static byte[] Details(Recipe recipe, object values) =>
                JsonSerializer.SerializeToUtf8Bytes(values, recipe.Shape, Shapes);
            private static byte[] Expected(Recipe recipe, object values) => Encoding.UTF8.GetBytes(Json(new
            {
                boundary = recipe.Boundary, applied = recipe.HistoryInputs(values),
                inputType = recipe.Shape.Name
            }));
            private static byte[] Source(string id, RecordedMatch cut, byte[] recording, byte[] inputs, byte[] expected) =>
                Encoding.UTF8.GetBytes(Json(new
                {
                    format = 1, recipe = id, origin = "simulator-generated", simulation = Duel.SimulationVersion,
                    state = Duel.StateFormat, cut.Seed, cut.Staged, cut.EndTick, cut.FinalFingerprint,
                    archiveSha256 = Hash(recording), inputsSha256 = Hash(inputs), expectedSha256 = Hash(expected)
                }));

            internal static (RecordedMatch Cut, byte[] Bytes, RidgeMap Terrain) ReadHostInput(string id)
            {
                var saved = ReadSaved(id, Path.Combine("Tests", "Fixtures", "Situations", id));
                return (saved.Cut, saved.Bytes, saved.Game.CheckpointTerrain);
            }

            private static (Duel Game, object Values, RecordedMatch Cut, byte[] Bytes, byte[]? ReplayedDigest) ReadSaved(string id, string directory,
                byte[]? original = null, byte[]? authored = null, RidgeMap? openingTerrain = null)
            {
                try { return Decode(id, directory, original, authored, openingTerrain); }
                catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
                {
                    throw new InvalidDataException($"Missing or malformed saved situation {id}.", error);
                }
            }

            private static (Duel Game, object Values, RecordedMatch Cut, byte[] Bytes, byte[]? ReplayedDigest) Decode(string id, string directory,
                byte[]? original, byte[]? authored, RidgeMap? prior)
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
                var expected = Expected(recipe, values);
                var source = Leaf("source.json");
                if (original != null && !bytes.SequenceEqual(original) || authored != null && !inputs.SequenceEqual(authored) ||
                    !inputs.SequenceEqual(Details(recipe, values)) || !Leaf("expected.json").SequenceEqual(expected))
                    throw new InvalidDataException($"Saved situation {id} differs from the approved recipe.");
                using var metadata = JsonDocument.Parse(source);
                if (metadata.RootElement.ValueKind != JsonValueKind.Object ||
                    !metadata.RootElement.TryGetProperty("archiveSha256", out var sha) ||
                    sha.ValueKind != JsonValueKind.String || sha.GetString() != Hash(bytes))
                    throw new InvalidDataException($"Changed situation archive for {id}.");
                var cut = RecordedMatch.Read(bytes, recipe.Scale?.Invoke() ?? RidgeScale.Default, out var openingTerrain, openingTerrain: prior);
                if (cut.Staged && cut.StartTick == 0 && cut.InputCount == 0 && cut.Timeline.Knowledge.WindowBytes == 0)
                    throw new InvalidDataException($"Staged opening {id} lacks original seat knowledge.");
                if (!source.SequenceEqual(Source(id, cut, bytes, inputs, expected)) ||
                    cut.InputCount != recipe.HistoryInputs(values))
                    throw new InvalidDataException($"Stale or mismatched situation {id}.");
                // Authoring already requires a forward verification from the
                // opening. Use that cursor's end state for the boundary and
                // equivalence checks instead of separately restoring the end.
                var cursor = original == null
                    ? cut.Timeline.Open(cut.Timeline.End, openingTerrain)
                    : cut.Timeline.Open(cut.Timeline.At(cut.StartTick, 0), openingTerrain);
                if (original != null) cursor.Advance(cut.EndTick, cut.InputCount);
                var game = cursor.VerifiedGame;
                if (cursor.Applied != cut.InputCount || game.Tick != cut.EndTick || !recipe.AtBoundary(game, values))
                    throw new InvalidDataException($"Wrong situation boundary for {id}: {recipe.Boundary}.");
                recipe.VerifyHistory?.Invoke(game,cut,values);
                // A late checkpoint can restore the right result without proving the prefix.
                // Reuse only an opening-to-end replay of every input and verification mark.
                byte[]? replayed = cursor.LoadedMark == 0 && cursor.VerifiedMarks == cut.FingerprintCount
                    ? System.Security.Cryptography.SHA256.HashData(bytes) : null;
                return (game, values, cut, bytes, replayed);
            }

            private static void CrossingHistory(Duel game, RecordedMatch cut)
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

            // The original setup runs only for explicit equivalence checks. Both
            // passes use the registered case body, including its independent oracles.
            private sealed class Comparison
            {
                private readonly HashSet<string> required;
                internal readonly bool Author;
                private readonly string? capture;
                internal Comparison(bool author, HashSet<string> required, string? capture = null)
                { Author = author; this.required = required; this.capture = capture; }
                internal readonly HashSet<string> Used = new(StringComparer.Ordinal);
                internal readonly Dictionary<MatchRecording, (string Id, int Index, Endpoint Start)> Active = new();
                internal readonly List<(string Id, Endpoint Start, Endpoint End, int Commands)> Results = new();

                internal void Begin(string id, Duel game, object values, MatchRecording recording)
                {
                    if (!required.Contains(id) || !ResolveRecipe(id).AtBoundary(game, values))
                        throw new InvalidDataException($"Unexpected start for {id}.");
                    if (capture != null)
                    {
                        // Capture this actual author invocation, never rerun a
                        // random prefix or choose another draw after failure.
                        bool ordinary = values is PreparationInputs && game.Tick == 0 && !game.StagedSource &&
                            recording.InputCount == RidgeCapacity.PairedSeats;
                        bool project = values is DuelChecks.ProjectRoadCaptureInputs road && game.StagedSource &&
                            !game.Solo && road.Applied == recording.InputCount;
                        if (!Author || Used.Contains(id) || !(ordinary || project || ResolveRecipe(id).CaptureTimeline))
                            throw new InvalidDataException("Unsupported original preparation capture.");
                        SavePreparedCut(id, Path.Combine(capture, id), game, values, recording, save:true);
                    }
                    Used.Add(id);
                    Active.Add(recording, (id, recording.InputCount, State(game, Details(ResolveRecipe(id), values))));
                }

                internal void Branch(string id, Duel game, string mode)
                {
                    if (!Used.Contains(id) || string.IsNullOrWhiteSpace(mode) || game.Recording is not MatchRecording trace)
                        throw new InvalidDataException($"Missing recorded branch for {id}/{mode}.");
                    Active.Add(trace, (id + "/" + mode, trace.InputCount, State(game, Encoding.UTF8.GetBytes(mode))));
                }

                internal void Direct(string id, object inputs, Duel game, string mode,
                    Func<(byte[] Evidence, int Commands)> run, bool validEndReport)
                {
                    if (capture != null || !required.Contains(id) || string.IsNullOrWhiteSpace(mode))
                        throw new InvalidDataException($"Unexpected direct branch for {id}/{mode}.");
                    var start = State(game, Details(ResolveRecipe(id), inputs));
                    var (payload, count) = run();
                    if (payload == null || payload.Length == 0 || count < 0)
                        throw new InvalidDataException($"Missing direct outcome for {id}/{mode}.");
                    Used.Add(id);
                    Results.Add((id + "/" + mode, start, State(game, payload, validEndReport), count));
                }

                internal void End(Duel game, MatchRecording recording, RecordedMatch history)
                {
                    if (!Active.Remove(recording, out var cut)) return;
                    using var bytes = new MemoryStream();
                    using var writer = new BinaryWriter(bytes, Encoding.UTF8, true);
                    if (history.InputCount < cut.Index) throw new InvalidDataException("Lost pre-cut input.");
                    for (int i = cut.Index; i < history.InputCount; ++i)
                    {
                        var input = history.Input(i);
                        writer.Write(input.Tick);
                        writer.Write(input.Seat);
                        writer.Write((byte)input.Origin);
                        writer.Write(input.Accepted);
                        DirectiveCodec.Write(writer, input.Order);
                        writer.Write(input.Data?.Length ?? -1);
                        if (input.Data != null) writer.Write(input.Data);
                    }
                    Results.Add((cut.Id, cut.Start, State(game, bytes.ToArray()), history.InputCount - cut.Index));
                }

                // Keep each channel independent so a redacted packet mismatch
                // cannot be mistaken for an order or authoritative-state change.
                internal sealed record Endpoint(string Payload, string World, string Knowledge, string Reports);
                private static Endpoint State(Duel game, byte[] extra, bool valid = true)
                {
                    using var bytes = new MemoryStream();
                    using var writer = new BinaryWriter(bytes, Encoding.UTF8, true);
                    // The invalid-state tests supply their own ordered row projection.
                    // Bind knowledge to that projection without forging a playable checkpoint.
                    string state = valid ? Hash(game.SaveState()) : Hash(extra);
                    var mark = new MatchMark(game.Tick, 0, Convert.FromHexString(state), null);
                    var window = MatchKnowledge.Window(game, mark);
                    writer.Write(window.WindowBytes);
                    window.WriteWindow(writer);
                    string knowledge = Hash(bytes.ToArray());
                    var reports = new string[valid ? game.SeatCount : 0];
                    for (int seat = 0; seat < reports.Length; seat++)
                    {
                        bytes.SetLength(0);
                        DuelWire.WriteView(writer, game.View(seat));
                        reports[seat] = Hash(bytes.ToArray());
                    }
                    return new Endpoint(Hash(extra), state, knowledge, string.Join(",", reports));
                }

                internal void RequireMatch(string key, Comparison restored)
                {
                    if (Results.Count != restored.Results.Count)
                        throw new InvalidDataException($"Changed branch count in {key}.");
                    for (int i = 0; i < Results.Count; ++i)
                    {
                        var a = Results[i];
                        var b = restored.Results[i];
                        if (a == b) continue;
                        var differences = new List<string>();
                        if (a.Id != b.Id) differences.Add("recipe order");
                        if (a.Commands != b.Commands) differences.Add("command count");
                        void Check(string phase, Endpoint x, Endpoint y)
                        {
                            if (x.Payload != y.Payload) differences.Add(phase == "start" ? "inputs" : "commands");
                            if (x.World != y.World) differences.Add(phase + " state");
                            if (x.Knowledge != y.Knowledge) differences.Add(phase + " knowledge");
                            if (x.Reports == y.Reports) return;
                            var left = x.Reports.Split(',');
                            var right = y.Reports.Split(',');
                            if (left.Length != right.Length) differences.Add(phase + " audience");
                            for (int seat = 0; seat < Math.Min(left.Length, right.Length); ++seat)
                                if (left[seat] != right[seat]) differences.Add($"{phase} seat {seat} report");
                        }
                        Check("start", a.Start, b.Start);
                        Check("end", a.End, b.End);
                        throw new InvalidDataException($"Changed {string.Join(", ", differences)} in {key}, branch {i} ({a.Id}).");
                    }
                }
            }

            private static readonly System.Threading.AsyncLocal<Comparison?> comparison = new();

            internal static void CheckResult(Duel game, MatchRecording source, RecordedMatch history) =>
                comparison.Value?.End(game, source, history);

            // Forked recordings belong to the originating recipe. Direct controls
            // exercise the owner without publishing an invalid state to a replay.
            internal static void CompareBranch(string id, Duel game, string mode) =>
                comparison.Value?.Branch(id, game, mode);

            internal static MatchRecording ContinueBranch(string id, Duel game, RecordedMatch prefix, string mode)
            {
                var recording = Register(game, game.Continue(prefix), id, game.CheckpointTerrain);
                CompareBranch(id, game, mode);
                return recording;
            }

            internal static void CompareDirect<T>(string id, T inputs, Duel game, string mode,
                Func<(byte[] Evidence, int Commands)> run, bool validEndReport) where T : class
            {
                if (comparison.Value is Comparison paired)
                    paired.Direct(id, inputs, game, mode, run, validEndReport);
                else run();
            }

            private static (string Suite, string Name, HashSet<string> Ids) SelectCase(string key)
            {
                if (!OwnsRecordingRoot(Home))
                    throw new InvalidOperationException("Use a case-owned recording directory.");
                var pieces = key.Split('.', 2);
                using var catalogue = JsonDocument.Parse(Read(Path.Combine("Tests", "Fixtures", "Situations", "catalogue.json"), 1 << 20));
                if (comparison.Value != null || pieces.Length != 2 || !Checks.CanRecordCase(pieces[0], pieces[1]) ||
                    catalogue.RootElement.GetProperty("version").GetInt32() != 1 ||
                    !catalogue.RootElement.GetProperty("cases").TryGetProperty(key, out var group))
                    throw new InvalidDataException($"Unknown local saved case {key}.");
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var element in group.EnumerateArray())
                    if (element.GetString() is not string id || !Known(id) || !ids.Add(id))
                        throw new InvalidDataException("Invalid saved case membership.");
                if (ids.Count == 0) throw new InvalidDataException("Empty saved case.");
                return (pieces[0], pieces[1], ids);
            }

            private static Comparison RunCase(string key, (string Suite, string Name, HashSet<string> Ids) selection,
                bool author, string? capture = null)
            {
                var run = new Comparison(author, selection.Ids, capture);
                comparison.Value = run;
                try
                {
                    Checks.RepeatCase(selection.Suite, selection.Name);
                    if (!run.Used.SetEquals(selection.Ids) || run.Active.Count != 0 || run.Results.Count < selection.Ids.Count)
                        throw new InvalidDataException($"Missing required transition in {key}.");
                    return run;
                }
                finally { comparison.Value = null; }
            }

            internal static void CompareCase(string key)
            {
                var selection = SelectCase(key);
                var original = RunCase(key, selection, true);
                var restored = RunCase(key, selection, false);
                original.RequireMatch(key, restored);
                Console.WriteLine($"EQUIVALENT {key} branches={restored.Results.Count} commands={restored.Results.Sum(r => r.Commands)}");
            }

            internal static void CaptureCase(string key, string destination)
            {
                var selection = SelectCase(key);
                // Multiple sites may be captured by their unchanged aggregate
                // owner. RunCase requires every distinct expected site exactly.
                if (!selection.Ids.All(id =>
                {
                    var recipe = ResolveRecipe(id);
                    return recipe.Shape == typeof(PreparationInputs) ||
                        recipe.Shape == typeof(DuelChecks.ProjectRoadCaptureInputs) || recipe.CaptureTimeline;
                }))
                    throw new InvalidDataException("Unsupported provisional preparation shape.");
                string final = Path.GetFullPath(destination);
                if (Directory.Exists(final) || File.Exists(final))
                    throw new IOException("Use a fresh capture output directory.");
                string pending = NewFolder("fixture-captures", Path.GetDirectoryName(final));
                try
                {
                    var result = RunCase(key, selection, true, pending);
                    // A green original assertion-bearing execution is required
                    // before these prepared cuts become a candidate output.
                    Directory.Move(pending, final);
                    Console.WriteLine($"CAPTURED {key} branches={result.Results.Count} commands={result.Results.Sum(r => r.Commands)}");
                }
                catch
                {
                    Console.Error.WriteLine($"Preserved unqualified capture in {pending}");
                    throw;
                }
            }

            internal static (Duel Game, T Inputs) Load<T>(string id, bool startGameplay = true,
                RidgeMap? openingTerrain = null, bool compareRecording = true) where T : class
            {
                var recipe = ResolveRecipe(id);
                if (recipe.Shape != typeof(T)) throw new InvalidDataException($"Wrong inputs for {id}.");
                var run = comparison.Value;
                Duel game;
                object values;
                MatchRecording recording;
                if (run?.Author == true)
                {
                    (game, values) = recipe.Author();
                    recording = game.Recording ?? Record(game,
                        MatchRecording.DefaultSnapshotEvery, MatchRecording.DefaultFingerprintEvery);
                }
                else
                {
                    var saved = ReadSaved(id, Path.Combine("Tests", "Fixtures", "Situations", id),
                        openingTerrain: openingTerrain);
                    game = saved.Game;
                    values = saved.Values;
                    recording = Register(game, game.Continue(saved.Cut), id, game.CheckpointTerrain);
                    // Finish re-encodes the actual recorder and checks this digest. An appended
                    // order, step or changed knowledge window still requires its own full replay.
                    if (saved.ReplayedDigest != null && current.Value is Scenario owner)
                        owner.matches.Single(t => ReferenceEquals(t.Capture, recording) &&
                            ReferenceEquals(t.Game, game)).ReplayedDigest = saved.ReplayedDigest;
                }
                // The first sibling remains cold. On subsequent author runs
                // preserve the same independent plan and deposit checks in replay.
                if (run?.Author == true && openingTerrain != null && current.Value is Scenario active)
                    active.matches.Single(t => ReferenceEquals(t.Capture, recording)).VerifiedTerrain = openingTerrain;
                if (compareRecording)
                    run?.Begin(id, game, values, recording);
                else if (run != null && !recipe.AtBoundary(game, values))
                    throw new InvalidDataException($"Unexpected direct start for {id}.");
                if (startGameplay) Scenario.StartTimedGameplay(game);
                return (game, (T)values);
            }

            private static (RecordedMatch Prefix, RecordedMatch Cut, Duel Game, object Values, RecordedMatch RestoredCut)
                SavePreparedCut(string id, string directory, Duel game, object values, MatchRecording history, bool save)
            {
                var recipe = ResolveRecipe(id);
                var prefix = history.Capture();
                RecordedMatch cut = prefix;
                if (recipe.VerifyHistory == null)
                {
                    var isolated = game.CaptureCheckpoint().Restore();
                    isolated.RestoreKnowledge(game.CaptureKnowledge());
                    using var recording = isolated.Record(prefix.SnapshotEvery, prefix.FingerprintEvery,
                        seed:prefix.Seed);
                    cut = recording.Capture();
                }
                if (cut.EndTick != prefix.EndTick || cut.FinalFingerprint != prefix.FinalFingerprint ||
                    cut.Staged != prefix.Staged || !recipe.AtBoundary(game, values))
                    throw new InvalidDataException($"Author missed {id}: {recipe.Boundary}.");
                var bytes = cut.Encode();
                var inputs = Details(recipe, values);
                var expected = Expected(recipe, values);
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
                // During preparation this exact recorder supplies immutable ground.
                // Verifying an existing fixture still reconstructs its terrain cold.
                var restored = ReadSaved(id, directory, bytes, inputs,
                    openingTerrain: save ? game.CheckpointTerrain.DepositGround() : null);
                VerifyEquivalent(id, game, restored.Game);
                return (prefix, cut, restored.Game, restored.Values, restored.Cut);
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
                    var (prefix, cut, restoredGame, restoredValues, restoredCut) =
                        SavePreparedCut(id, directory, game, values, history, save);
                    if (!save && values is DuelChecks.QueuedIntentInputs queue)
                    {
                        // Exercise the complete original stream and the rebased stream.
                        Register(restoredGame, restoredGame.Continue(restoredCut), id);
                        DuelChecks.CheckQueuedIntent(game, queue);
                        DuelChecks.CheckQueuedIntent(restoredGame, (DuelChecks.QueuedIntentInputs)restoredValues);
                        VerifyEquivalent(id, game, restoredGame);
                    }
                    else if (ReferenceEquals(cut, prefix) && game.Tick == prefix.EndTick &&
                        history.InputCount == prefix.InputCount &&
                        MatchRecording.Fingerprint(game).SequenceEqual(prefix.Marks[^1].Hash))
                    {
                        // ReadSaved matched the exact emitted bytes before
                        // replaying them from the opening. Credit only that
                        // unchanged registered trace, never a rebased cut.
                        var trace = scope.matches.SingleOrDefault(t =>
                            ReferenceEquals(t.Game, game) && ReferenceEquals(t.Capture, history));
                        if (trace != null) trace.VerifiedSetup = trace.Sealed = prefix;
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
                if (!original.SaveState().SequenceEqual(restored.SaveState()) || original.SeatCount != restored.SeatCount)
                    throw new InvalidDataException($"Saved situation {id} changed authoritative state.");
                if (!Window(original).SameWindow(Window(restored)))
                    throw new InvalidDataException($"Saved situation {id} changed the legal knowledge window.");
                for (int seat = 0; seat < original.SeatCount; seat++)
                    if (!Packet(original, seat).SequenceEqual(Packet(restored, seat)))
                        throw new InvalidDataException($"Saved situation {id} changed seat {seat} report.");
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
