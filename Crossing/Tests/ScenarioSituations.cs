#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    internal sealed partial class Scenario
    {
        internal enum Origin { Recorded, Authored, Adversarial }

        // The recipe is test source. One instance owns one private realization
        // at a time, inside a single managed case. Construct another instance
        // for an independent hidden draw. No file or process-global cache.
        internal sealed partial class Situation
        {
            private readonly string name;
            private readonly Origin origin;
            private Scenario? owner;
            private Func<Duel>? author;
            private Cut? saved;
            private Parameters? captured;
            private readonly object gate = new();

            internal Situation(string id, int version, Origin origin)
            {
                if (string.IsNullOrWhiteSpace(id) || version < 1 || !Enum.IsDefined(origin))
                    throw new ArgumentException("A situation requires an identity, positive version and valid origin.");
                name = $"{id} v{version} {origin}";
                this.origin = origin;
            }

            // Freeze a qualified live or archived comparison cut once. The requested
            // draw belongs to the host (the archive carries only the assignment).
            // Applied counts the producer's prerequisite commands before rebasing.
            // No mutable Duel or caller-owned buffer participates in warm reuse.
            internal sealed class Parameters
            {
                internal readonly int? Draw, Assigned;
                internal readonly int Applied;
                internal readonly string Identity;
                internal readonly bool StagedWitness;

                internal static void RequireRealized(RidgeMap terrain)
                {
                    if (!terrain.HasPrivateDeposits || terrain.DepositProposal)
                        throw new ArgumentException("A proposal or a seat report cannot identify a private host.");
                }

                internal Parameters(Duel host, int? requestedDraw, int applied)
                {
                    ArgumentNullException.ThrowIfNull(host);
                    var terrain = host.CheckpointTerrain;
                    var roster = host.Participants;
                    RequireRealized(terrain);
                    if (applied < 0 ||
                        roster.Paired != requestedDraw.HasValue ||
                        requestedDraw is int draw && (uint)draw >= (uint)terrain.PairedDrawCount)
                        throw new ArgumentException("Expected an occupied private host, legal draw and command cursor.");
                    Draw = requestedDraw;
                    Assigned = roster.Paired ? host.StartDraw : null;
                    Applied = applied;
                    StagedWitness = host.StagedSource;

                    // The production state digest binds starts, clock, custody,
                    // pending operations and all mutable simulation data. Fog
                    // history is deliberately outside it and needs its own seal.
                    var opening = MatchRecording.Checkpoint(host, 0);
                    using var facts = new MemoryStream();
                    using (var writer = new BinaryWriter(facts, Encoding.UTF8, true))
                        MatchKnowledge.Window(host, opening).WriteWindow(writer);
                    var scale = terrain.Scale;
                    Identity = Digest(new {
                        Draw, Assigned, Applied, host.Map, host.Solo, terrain.FreePlacement,
                        host.ActiveMask, host.GuardSpeedMmPerSecond, host.ConfigRevision,
                        host.Tick, host.Paused, host.StepPending, roster.Paired,
                        participants = Enumerable.Range(0, roster.Count).Select(i => {
                            var r = roster[i];
                            return new { r.Id, r.Team, r.Faction, r.Controller, r.Neutral, r.Sight, r.Control };
                        }),
                        seed = host.Recording?.SourceSeed ?? host.SourceSeed,
                        survey = terrain.Blueprint(), scale.PhysicalRevision, scale.PresentationRevision,
                        profile = scale.Profile.Identity, rules = host.Config.Encode(),
                        placements = Enumerable.Range(0, terrain.SiteTotal).Select(i => new {
                            terrain.Site(i).X, terrain.Site(i).Y, yieldCode = terrain.DepositYield(i) }),
                        state = RecordedMatch.Hex(opening.Hash), knowledge = Hash(facts.ToArray())
                    });
                }
            }

            internal static Parameters Inputs(Duel expected, int? requestedDraw, int applied) =>
                new(expected, requestedDraw, applied);

            private static string Digest(object row) => Hash(Encoding.UTF8.GetBytes(Json(row)));

            private string Key(Parameters p)
            {
                ArgumentNullException.ThrowIfNull(p);
                return Digest(new {
                    name, build = typeof(Checks).Module.ModuleVersionId, simulation = typeof(Duel).Module.ModuleVersionId,
                    controls = ScenarioCommand.Controls(), p.Identity, p.StagedWitness
                });
            }

            // A retained reproduction can belong to any roster. Authenticate
            // its bytes before the production reader sees them. Only commands
            // through the requested cursor are evidence for a failing prefix.
            internal static Duel FromArchive(byte[] bytes, string sha256, int tick, int applied,
                Origin origin, RidgeScaleSnapshot? scale = null)
            {
                if (current.Value == null || current.Value.manualSources ||
                    origin is not (Origin.Recorded or Origin.Authored) || applied < 0)
                    throw new InvalidOperationException("Expected a managed scope, valid origin and exact command cursor.");
                var copy = (byte[])bytes.Clone();
                if (!string.Equals(Hash(copy), sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Wrong retained situation bytes.");
                var history = RecordedMatch.Read(copy, scale ?? RidgeScale.Default, out var terrain);
                if (history.Staged != (origin == Origin.Authored))
                    throw new InvalidDataException("Wrong retained situation origin.");
                var point = history.Timeline.At(tick, applied);
                var cursor = history.Timeline.Open(history.Timeline.At(history.StartTick, 0), terrain);
                cursor.Advance(point.Tick, point.Applied);
                return Track(cursor.VerifiedGame, $"{origin} {sha256} at {tick}/{applied}",
                    openingTerrain: terrain);
            }

            // A refusal witness has no game-valued result and cannot supply
            // a valid branch. Exercise the reader itself, not a test predicate.
            internal void ExpectInvalidArchive(byte[] bytes, RidgeScaleSnapshot scale)
            {
                if (origin != Origin.Adversarial)
                    throw new InvalidOperationException("Use a dedicated adversarial recipe.");
                try { RecordedMatch.Read(bytes, scale).Verify(); }
                catch (InvalidDataException) { return; }
                throw Assertion($"{name} unexpectedly admitted the archive.", null);
            }

            // A recorded paired position retains the assigned pads, not
            // the host-only recommendations. Carry only the prior selections,
            // scoped to the exact branch before its first change.
            internal sealed record Assignment(int Requested, int Assigned, int FirstHauler, int SecondHauler);
            internal Assignment Opening(Duel branch)
            {
                lock (gate)
                {
                    if (owner == null || owner != current.Value || saved?.Opening == null ||
                        branch.Recording == null || branch.Recording.InputCount != 0 ||
                        !owner.matches.Any(t => t.Game == branch && t.Capture == branch.Recording && t.Origin == saved.Label) ||
                        RecordedMatch.Hex(MatchRecording.Fingerprint(branch)) != saved.Fingerprint)
                        throw new InvalidOperationException("No verified recommendation for this branch.");
                    return saved.Opening;
                }
            }

            // Always restore through the production cursor. Its checkpoint
            // reader validates the physical survey, exact hidden rows and
            // canonical bytes. Its knowledge window carries both legal views.
            private sealed record Cut(string Key, RecordedMatch Checkpoint, RidgeMap Terrain,
                int? Assigned, int Applied, string Fingerprint, string Label,
                byte[] Bytes, string ArchiveDigest, Assignment? Opening)
            {
                internal Duel Restore(string expected)
                {
                    if (expected != Key || Hash(Bytes) != ArchiveDigest)
                        throw new InvalidDataException("Stale or damaged situation checkpoint.");
                    var timeline = Checkpoint.Timeline;
                    var cursor = timeline.Open(timeline.End, Terrain);
                    var game = cursor.VerifiedGame;
                    if (cursor.Applied != 0 || (game.Participants.Paired ? game.StartDraw : (int?)null) != Assigned || game.Tick != Checkpoint.EndTick ||
                        game.StagedSource != Checkpoint.Staged || game.SourceSeed != Checkpoint.Seed ||
                        Checkpoint.FinalFingerprint != Fingerprint)
                        throw new InvalidDataException("Situation checkpoint lost its source cut.");
                    return game;
                }
            }

            private Cut Prepare(Scenario scope, Parameters p, string key, Func<Duel> setup)
            {
                int before = scope.matches.Count;
                var game = setup();
                var trace = scope.matches.Skip(before).SingleOrDefault(t => t.Game == game && t.Capture == game.Recording)
                    ?? throw new InvalidOperationException("Setup must return its own newly tracked Scenario game.");
                int? request = Request(game);
                if (Key(p) != key || game.StagedSource != (origin == Origin.Authored) ||
                    origin == Origin.Recorded && p.StagedWitness ||
                    game.Participants.Paired && game.Deployment != null && game.Deployment.AssignedDraw != game.StartDraw ||
                    Inputs(game, request, trace.Capture.InputCount).Identity != p.Identity)
                    throw new InvalidDataException("Setup disagrees with the declared situation.");

                // Keep all real prerequisite commands in the normal failure
                // bundle. Validate from the opening once, before publishing.
                var prefix = trace.Capture.Capture();
                var terrain = game.CheckpointTerrain.DepositGround();
                VerifyHistory(prefix, scope.reportVerification, terrain);
                trace.VerifiedTerrain = terrain;
                trace.VerifiedSetup = trace.Sealed = prefix;
                trace.Capture.Dispose();
                return Seal(game, game, prefix, p, key);
            }

            private static int? Request(Duel game) => game.Participants.Paired
                ? game.Deployment?.RequestedDraw ?? game.StartDraw : null;

            // Capture the original absolute cursor while the case still owns
            // the live producer. Verify its whole chronology without detaching
            // the recorder. Scenario.Finish verifies the extended stream too.
            internal Parameters Capture(Duel source)
            {
                ArgumentNullException.ThrowIfNull(source);
                var scope = current.Value;
                if (scope == null || scope.manualSources || origin == Origin.Adversarial)
                    throw new InvalidOperationException("Capture requires a managed, non-adversarial case.");
                lock (gate)
                {
                    if (owner != null)
                        throw new InvalidOperationException("A situation cannot change its producer.");
                    var trace = scope.matches.SingleOrDefault(t => t.Game == source && t.Capture == source.Recording &&
                        t.Sealed == null && t.Error == null)
                        ?? throw new InvalidOperationException("The case must own the active source recorder.");
                    if (source.StagedSource != (origin == Origin.Authored))
                        throw new InvalidDataException("Unexpected source origin.");
                    var prefix = trace.Capture.Capture();
                    if (prefix.Staged != source.StagedSource || prefix.EndTick != source.Tick ||
                        prefix.InputCount != trace.Capture.InputCount)
                        throw new InvalidDataException("The live source moved during capture.");
                    var p = Inputs(source, Request(source), prefix.InputCount);
                    var key = Key(p);
                    // Check one live producer cold before letting its terrain
                    // seed the independent seal and subsequent trace checks.
                    scope.VerifyTrace(prefix);
                    var terrain = source.CheckpointTerrain.DepositGround();
                    var copy = source.CaptureCheckpoint().Restore();
                    copy.RestoreKnowledge(source.CaptureKnowledge());
                    if (source.Recording != trace.Capture || trace.Capture.InputCount != prefix.InputCount ||
                        Inputs(copy, p.Draw, prefix.InputCount).Identity != p.Identity || Key(p) != key)
                        throw new InvalidDataException("The isolated copy lost the verified source cut.");
                    var next = Seal(source, copy, prefix, p, key);
                    trace.VerifiedTerrain = terrain;
                    owner = scope;
                    captured = p;
                    saved = next;
                    return p;
                }
            }

            internal Duel Restore(Parameters input, int? snapshotEvery = null, int? fingerprintEvery = null)
            {
                lock (gate)
                {
                    if (owner == null || owner != current.Value || owner.manualSources || captured == null ||
                        !ReferenceEquals(input, captured) || saved == null)
                        throw new InvalidOperationException("Expected this case's captured situation.");
                    // A restored branch can close its valid recording before
                    // the test mutates that same live game for an adverse control.
                    var game = saved.Restore(Key(input));
                    Record(game, snapshotEvery, fingerprintEvery, origin: saved.Label, openingTerrain: saved.Terrain);
                    return game;
                }
            }

            private Cut Seal(Duel source, Duel detached, RecordedMatch prefix, Parameters p, string key)
            {
                var terrain = source.CheckpointTerrain.DepositGround();
                var rules = source.Config;
                using var recorder = detached.Record(prefix.SnapshotEvery, prefix.FingerprintEvery, seed:prefix.Seed);
                var cut = recorder.Capture();
                if (cut.EndTick != prefix.EndTick || cut.Staged != prefix.Staged ||
                    cut.FinalFingerprint != prefix.FinalFingerprint || cut.InputCount != 0)
                    throw new InvalidDataException("Setup changed while sealing its checkpoint.");
                // Parse the encoded form once, including its private knowledge
                // window. No decoded object or backing bytes leave this owner.
                var bytes = cut.Encode();
                var digest = Hash(bytes);
                var decoded = RecordedMatch.Read(bytes, terrain.Scale, out var verifiedTerrain, rules, terrain);
                if (decoded.Seed != prefix.Seed || decoded.Staged != prefix.Staged ||
                    decoded.EndTick != prefix.EndTick || decoded.InputCount != 0 || verifiedTerrain == null ||
                    !decoded.Timeline.Knowledge.SameWindow(cut.Timeline.Knowledge))
                    throw new InvalidDataException("Encoded situation changed during readback.");
                var opening = source.Participants.Paired && source.Deployment is RidgeDeployment plan
                    ? new Assignment(plan.RequestedDraw, plan.AssignedDraw, plan.Home(0).Hauler, plan.Home(1).Hauler)
                    : null;
                string placement = p.Draw.HasValue ? $"draw {p.Draw}/{p.Assigned}" : $"roster {source.SeatCount}";
                string label = $"{name} {key} {placement} at {prefix.EndTick}/{prefix.InputCount} {digest}";
                return new Cut(key, decoded, verifiedTerrain, p.Assigned, prefix.InputCount, prefix.FinalFingerprint,
                    label, bytes, digest, opening);
            }

            internal Duel Fork(Parameters inputs, Func<Duel> setup, int? snapshotEvery = null, int? fingerprintEvery = null)
            {
                ArgumentNullException.ThrowIfNull(setup);
                var scope = current.Value;
                if (scope == null || scope.manualSources || origin == Origin.Adversarial)
                    throw new InvalidOperationException("A situation requires a managed Scenario scope.");
                lock (gate)
                {
                    if (owner != null && (scope != owner || setup != author))
                        throw new InvalidOperationException("A situation cannot change its case or setup callback.");
                    owner = scope;
                    author = setup;
                    string key = Key(inputs);
                    if (saved?.Key != key)
                    {
                        saved = null;
                        var next = Prepare(scope, inputs, key, setup);
                        var first = next.Restore(key);
                        saved = next;
                        return Track(first, next.Label, snapshotEvery, fingerprintEvery, next.Terrain);
                    }
                    return Track(saved.Restore(key), saved.Label, snapshotEvery, fingerprintEvery, saved.Terrain);
                }
            }

            // Focused controls. A private draw is shared for the two matched
            // constructions, never regenerated from its public seed.
            internal static void Check()
            {
                const string caseId = "SCENARIOS.Scenario.SituationChecks";
                static void Require(bool ok, string failure)
                {
                    if (!ok) throw Assertion(failure, null);
                }
                static void Reject<T>(Action attempt, string message) where T : Exception
                {
                    try { attempt(); }
                    catch (T) { return; }
                    throw Assertion(message, null);
                }
                static Contact Home(Duel game) =>
                    game.View(0).Units.Single(c => c.Seat == 0 && c.Kind == Hull.Base);
                var survey = RidgeMap.Generate(68231, true);
                var field = survey.WithPrivateDeposits();
                var rules = RidgeConfig.Standard;
                var recipe = new Situation("r55/paid-worker", 1, Origin.Recorded);
                int builds = 0;
                Duel PaidOn(RidgeMap occupied, Side firstSide = Side.Custodians)
                {
                    var d = Open(Arena.Ridge, firstSide, RidgeSeats.OtherFaction(firstSide), rules, survey:occupied);
                    Order(d, 0, new Directive(Maneuver.Commit, 1));
                    Order(d, 1, new Directive(Maneuver.Commit, 1));
                    d.Step();
                    Order(d, 0, new Directive(Maneuver.Train, Home(d).Id, (int)Hull.Worker));
                    return d;
                }
                Duel Natural() => PaidOn(field);
                Duel Setup() { ++builds; return Natural(); }

                var control = Natural();
                var input = Inputs(control, 0, 3);
                var liveRecipe = new Situation("r55/paid-live", 1, Origin.Recorded);
                var journal = control.Recording!;
                var trace = current.Value!.matches.Single(t => ReferenceEquals(t.Capture, journal));
                var (_, end) = ReplayExport(control, journal, control.CheckpointTerrain);
                Require(trace.Replayed(trace.Snapshot()) && end.VerifiedGame.SaveState().SequenceEqual(control.SaveState()),
                    "Verified export did not cover the actual live cursor.");
                Reject<InvalidOperationException>(() => liveRecipe.Capture(new Duel(Arena.Ridge,
                    Side.Custodians, Side.FarShore, rules, survey:field)), "Untracked source supplied a branch.");
                Reject<InvalidDataException>(() => new Situation("r55/mislabel", 1, Origin.Authored).Capture(control),
                    "A natural source claimed authored provenance.");
                Reject<InvalidOperationException>(() => new Situation("r55/adverse", 1, Origin.Adversarial).Capture(control),
                    "An adversarial recipe captured a valid source.");
                var capturedInput = liveRecipe.Capture(control);
                Require(capturedInput.Applied == 3 && capturedInput.Identity == input.Identity &&
                    control.Recording == journal, "Live capture lost the paid prefix or detached its source.");
                Reject<InvalidOperationException>(() => liveRecipe.Restore(input), "Borrowed another cut declaration.");
                Reject<InvalidOperationException>(() => liveRecipe.Capture(control), "Replaced a live cut.");
                Run("foreign live case", () =>
                {
                    Reject<InvalidOperationException>(() => liveRecipe.Restore(capturedInput), "Foreign case restored live cut.");
                    Reject<InvalidOperationException>(() => new Situation("foreign", 1, Origin.Recorded).Capture(control),
                        "Foreign case captured a producer.");
                }, "foreign live case", silent:true);
                var a = recipe.Fork(input, Setup);
                var b = recipe.Fork(input, Setup);
                var original = recipe.saved!;
                var suggestion = recipe.Opening(a);
                var live = control.Deployment!;
                Require(suggestion.Requested == live.RequestedDraw && suggestion.Assigned == live.AssignedDraw &&
                    suggestion.FirstHauler == live.Home(0).Hauler && suggestion.SecondHauler == live.Home(1).Hauler &&
                    a.Deployment == null && a.StartDraw == suggestion.Assigned, "Lost the host-selected opening.");
                Reject<InvalidOperationException>(() => recipe.Opening(control), "Unrelated game borrowed recommendations.");
                var paid = Home(control).Jobs.Single();
                var first = control.View(0);
                var cancel = new Directive(Maneuver.CancelJob, Home(control).Id, paid.Id);
                Require(builds == 1 && original.Applied == 3 && control.Tick == 1 &&
                    control.Recording!.InputCount == original.Applied && a.Recording!.InputCount == 0 &&
                    paid.Kind == Hull.Worker && paid.Alloy == rules.Price(Hull.Worker) && paid.Alloy > 0 &&
                    first.Stock == rules.StartAlloy - paid.Alloy && paid.Duration > 1,
                    "The recipe must stop after the third real command at the first paid reservation.");
                var state = control.SaveState();
                foreach (var d in new[] { a, b })
                {
                    Require(state.SequenceEqual(d.SaveState()) && d.CheckpointTerrain.SameDeposits(field) &&
                        !d.StagedSource && Home(d).Jobs.Single().Equals(paid) && Home(d).QueueTicks == paid.Duration &&
                        RidgeRecruitment.From(d.View(0)).Queued == 1 && RidgeRecruitment.From(d.View(1)).Queued == 0,
                        "Lost payment, timer, reservation, private origin or staged status.");
                    for (int seat = 0; seat < d.SeatCount; ++seat)
                    {
                        var before = control.View(seat);
                        var after = d.View(seat);
                        Require(before.Layout.SameDeposits(after.Layout) && before.Remaining.SequenceEqual(after.Remaining) &&
                            before.SurveyTicks.SequenceEqual(after.SurveyTicks) &&
                            before.Exploration is { } land && land.SameCoverage(after.Exploration) &&
                            after.Units.All(c => c.Seat == seat || c.Jobs.Length == 0),
                            "A branch lost or exposed private knowledge.");
                    }
                }
                Require(!a.Apply(1, cancel) && a.Apply(0, cancel) && !a.Apply(0, cancel) &&
                    a.View(0).Stock == rules.StartAlloy && RidgeRecruitment.From(a.View(0)).Queued == 0 &&
                    Home(a).QueueTicks == 0 && state.SequenceEqual(b.SaveState()),
                    "Only one owner cancellation can refund the ticket, and only on its branch.");
                b.Step();
                control.Step();
                Require(Home(b).QueueTicks == paid.Duration - 1 && Home(b).Jobs.Single().Id == paid.Id &&
                    b.SaveState().SequenceEqual(control.SaveState()) && a.Tick == 1,
                    "The unmodified branch did not advance exactly like the original paid game.");

                // Continue the still-attached source past capture, including
                // a same-tick refusal and one paid cancellation. The cut must
                // still restore before either command, at the original timer.
                Require(!control.Apply(1, cancel) && control.Apply(0, cancel) && journal.InputCount == 5,
                    "The original recorder lost subsequent commands.");
                Require(!trace.Replayed(journal.Capture()), "An earlier cursor covered commands appended after capture.");
                var (continued, continuedEnd) = ReplayExport(control, journal, field);
                var continuedStart = continued.Timeline.Open(continued.Timeline.At(1, 3), field).VerifiedGame;
                var restoredLive = liveRecipe.Restore(capturedInput);
                Require(continued.InputCount == 5 && continued.EndTick == 2 &&
                    continuedStart.SaveState().SequenceEqual(state) &&
                    continuedEnd.Applied == 5 && continuedEnd.VerifiedGame.SaveState().SequenceEqual(control.SaveState()) &&
                    restoredLive.Tick == 1 && restoredLive.SaveState().SequenceEqual(state) &&
                    restoredLive.Recording!.InputCount == 0 && Home(restoredLive).QueueTicks == paid.Duration,
                    "Continued replay or restored cut lost its exact cursor.");

                Reject<InvalidOperationException>(() => ReplayExport(restoredLive, journal, field),
                    "An independent game was allowed to verify another owner's recorder.");
                // Finish reads the recorder's disposal snapshot. A same-tick
                // rejection changes its input cursor without advancing time.
                foreach (bool append in new[] { false, true })
                {
                    var owned = restoredLive.CaptureCheckpoint().Restore();
                    owned.RestoreKnowledge(restoredLive.CaptureKnowledge());
                    var writer = Record(owned, openingTerrain:field);
                    var lease = current.Value!.matches.Single(t => ReferenceEquals(t.Capture, writer));
                    using (writer)
                    {
                        ReplayExport(owned, writer, field);
                        if (append) Require(!owned.Apply(1, cancel), "Opponent cancelled the paid ticket.");
                    }
                    Require(lease.Error == null && lease.Sealed != null && lease.Sealed.EndTick == restoredLive.Tick &&
                        lease.Sealed.InputCount == (append ? 1 : 0) && lease.Replayed(lease.Sealed) == !append,
                        "Disposal reused an older input cursor or failed to recognize its exact archive.");
                }

                Reject<ArgumentException>(() => Inputs(control, -1, 3), "Accepted malformed draw.");
                Reject<InvalidOperationException>(() => recipe.Fork(input, Natural), "Replaced recipe callback.");
                Run("foreign case", () => Reject<InvalidOperationException>(() => recipe.Fork(input, Setup),
                    "Borrowed a checkpoint across case scopes."), "foreign case", silent:true);
                Reject<InvalidOperationException>(() => recipe.Opening(a), "Altered game borrowed recommendations.");
                var negative = new Situation("r55/broken-archive", 1, Origin.Adversarial);
                Reject<InvalidOperationException>(() => negative.Fork(input, Setup), "Adverse recipe produced a game.");
                Reject<InvalidOperationException>(() => negative.ExpectInvalidArchive(original.Bytes, field.Scale),
                    "A good archive satisfied a refusal witness.");
                var damaged = (byte[])original.Bytes.Clone();
                damaged[0] ^= 1;
                negative.ExpectInvalidArchive(damaged, field.Scale);
                Reject<InvalidDataException>(() => (original with { Bytes = damaged }).Restore(original.Key),
                    "Reused mutated bytes from the checkpoint cache.");
                Reject<InvalidDataException>(() => FromArchive(damaged, original.ArchiveDigest, 1, 0, Origin.Recorded),
                    "Wrong retained bytes selected.");
                var prior = FromArchive(original.Bytes, original.ArchiveDigest, 1, 0, Origin.Recorded);
                Require(state.SequenceEqual(prior.SaveState()), "Retained archive changed a paid cut.");
                var other = survey.WithPrivateDeposits();
                Require(field.Code == other.Code && field.SameSurvey(other) && !field.SameDeposits(other),
                    "Missing same-survey private-placement contrast.");
                var paired = continued;
                Require(paired.Timeline.Knowledge.WindowBytes == 0 && control.Participants.Paired,
                    "The paired no-window control needs an ordinary founding history.");
                var pairedBytes = paired.Encode();
                var warmPair = RecordedMatch.Read(pairedBytes, field.Scale, out var detached, rules, field);
                Require(detached != null && !ReferenceEquals(detached, field) && detached.SameDeposits(field) &&
                    ReferenceEquals(detached.Survey, field.Survey) && warmPair.Encode().SequenceEqual(pairedBytes),
                    "Paired replay must reconstruct its own private layer on the verified public survey.");
                int endTick = paired.EndTick;
                var coldWindow = paired.Window(endTick, endTick);
                var warmWindow = paired.Window(endTick, endTick, field);
                var coldGame = coldWindow.Open(endTick).VerifiedGame;
                var warmGame = warmWindow.Timeline.Open(warmWindow.Timeline.End, field).VerifiedGame;
                Require(coldWindow.Encode().SequenceEqual(warmWindow.Encode()) &&
                    !ReferenceEquals(coldGame, warmGame), "A warm window changed the archive or reused mutable state.");
                VerifyEquivalent("warm window",coldGame,warmGame);

                var wrongSurvey = RidgeMap.Reference.WithPrivateDeposits();
                Require(!field.SameSurvey(wrongSurvey), "Missing different survey witness.");
                var body = field.Scale.For(Side.Custodians, Hull.Worker);
                var wrongScale = field.Scale.With(new RidgeScaleEdit(body.Key, width:2*body.Width));
                var rows = Enumerable.Range(0, field.SiteTotal).Select(id =>
                {
                    var site = field.Site(id);
                    return (id, site.X, site.Y);
                }).ToArray();
                var resized = survey.WithScale(wrongScale).WithDeposits(rows, host:true,
                    yields:Enumerable.Range(0, field.SiteTotal).Select(field.DepositYield).ToArray());
                Require(!ReferenceEquals(resized.Scale,field.Scale), "Missing different scale witness.");
                foreach (var wrong in new[] { other, wrongSurvey, resized })
                {
                    Reject<InvalidDataException>(() => paired.Window(endTick, endTick, wrong),
                        "A warm window accepted mismatched terrain.");
                    Reject<InvalidDataException>(() => Scenario.Fork(paired, endTick, openingTerrain: wrong),
                        "A warm scenario fork accepted mismatched terrain.");
                }
                Reject<InvalidDataException>(() => RecordedMatch.Read(pairedBytes, field.Scale, out _, rules, other),
                    "A paired archive borrowed an unrelated realization on the same survey.");
                var reused = RecordedMatch.Read(original.Bytes, field.Scale, out var terrain);
                Require(terrain != null && terrain.SameDeposits(field), "Decoded cut lost its verified private terrain.");
                Reject<InvalidDataException>(() => reused.Timeline.Open(reused.Timeline.End, other),
                    "Warmed cursor accepted different private deposits on an identical survey.");
                Reject<ArgumentException>(() => Parameters.RequireRealized(survey), "Accepted unrealized deposits.");
                Reject<ArgumentException>(() => Inputs(control, null, 3), "Missing paired draw.");
                Reject<ArgumentException>(() => Inputs(control, 0, -1), "Negative command cursor.");
                Reject<InvalidDataException>(() => original.Restore(recipe.Key(Inputs(control, 0, 3))),
                    "A later tick borrowed an earlier reservation.");
                Reject<InvalidDataException>(() => original.Restore(recipe.Key(Inputs(prior, 0, 2))),
                    "A different command cursor borrowed the same state.");
                Reject<InvalidDataException>(() => original.Restore(recipe.Key(Inputs(PaidOn(other), 0, 3))),
                    "Accepted a different private realization on an identical survey.");
                Reject<InvalidDataException>(() => new Situation("r55/wrong-side", 1, Origin.Recorded)
                    .Fork(input, () => PaidOn(field, Side.FarShore)), "Published a swapped faction.");
                Reject<InvalidDataException>(() => new Situation("r55/wrong-private", 1, Origin.Recorded)
                    .Fork(input, () => PaidOn(other)), "Published an independently realized private table.");
                Reject<InvalidDataException>(() => RecordedMatch.Read(original.Bytes, control.Scale, out _,
                    openingTerrain:other), "Warm archive accepted another private table on the same survey.");
                Reject<InvalidDataException>(() => (original with { Terrain = other }).Restore(original.Key),
                    "The production reader accepted mismatched hidden deposits.");
                Require(rules.TrySet(RidgeConfig.IndexOf("startAlloy"), 500, out var revised),
                    "Invalid changed Admin rule for the stale-checkpoint control.");
                rules = revised;
                var changed = Inputs(Natural(), 0, 3);
                Reject<InvalidDataException>(() => original.Restore(recipe.Key(changed)),
                    "Accepted a cut under different economic rules.");
                var replacement = recipe.Fork(changed, Setup);
                Require(builds == 2 && replacement.Config.Equals(revised) &&
                    replacement.View(0).Stock == revised.StartAlloy - paid.Alloy &&
                    first.Stock != replacement.View(0).Stock && state.SequenceEqual(original.Restore(original.Key).SaveState()),
                    "A rule edit must rebuild from the recipe without mutating the earlier cut.");
                ObserveOutcome("paid-worker-fork-cancel-and-step", new
                {
                    CutTick = restoredLive.Tick, CutCursor = capturedInput.Applied, ContinuedTick = continued.EndTick,
                    ContinuedCursor = continuedEnd.Applied, CancelledQueue = Home(a).QueueTicks,
                    AdvancedQueue = Home(b).QueueTicks, RecipeBuilds = builds
                }, caseId);

                // A legal Admin sight change leaves both seats a remembered
                // building. No fake contacts, job bytes or reservation writes.
                Require(revised.TrySet(RidgeConfig.IndexOf("queueLimit"), 1, out var single),
                    "The paid contention control needs a one-ticket works.");
                Duel PrepareWork(Duel game)
                {
                    Order(game, 0, new Directive(Maneuver.Commit, 1));
                    Order(game, 1, new Directive(Maneuver.Commit, 1));
                    game.Step();
                    Order(game, 0, new Directive(Maneuver.Pause, 1));
                    Order(game, 0, new Directive(Maneuver.Tune, RidgeConfig.FogIndex, 0, game.ConfigRevision));
                    Require(game.View(0).ReportedContact(game.FoundingId(1)) != null,
                        "Admin reveal never established the positive contact.");
                    Order(game, 0, new Directive(Maneuver.Tune, RidgeConfig.FogIndex, 1, game.ConfigRevision));
                    Order(game, 0, new Directive(Maneuver.Pause, 0));
                    Order(game, 0, new Directive(Maneuver.Found, 0, (int)WorksAction.Commission));
                    Order(game, 0, new Directive(Maneuver.Gather, RidgeHomestead.OpeningId(0, 1),
                        RidgeLayout.HomeNode(game.View(0).HomePad), flags:OrderFlags.Direct));
                    Order(game, 0, new Directive(Maneuver.Train, Home(game).Id, (int)Hull.Worker));
                    return game;
                }
                Duel Fixture() => PrepareWork(Staged(new Duel(Arena.Ridge, Side.Custodians, Side.FarShore,
                    single, solo:true, survey:field)));
                var natural = PrepareWork(Open(Arena.Ridge, Side.Custodians, Side.FarShore, single, solo:true, survey:field));
                var declared = Inputs(natural, 0, 9);
                Reject<InvalidDataException>(() =>
                    new Situation("r55/staged-as-natural", 1, Origin.Recorded).Fork(declared, Fixture),
                    "A staged setup claimed production-recorded provenance.");
                var authored = new Situation("r55/paid-gather", 1, Origin.Authored);
                var advance = authored.Fork(declared, Fixture);
                var refund = authored.Fork(declared, Fixture);
                var naturalCut = natural.SaveState();
                int gatherer = RidgeHomestead.OpeningId(0, 1);
                int contender = RidgeHomestead.OpeningId(0, 2);
                var train = new Directive(Maneuver.Train, Home(natural).Id, (int)Hull.Worker);
                var ticket = Home(natural).Jobs.Single();
                var undo = new Directive(Maneuver.CancelJob, train.Unit, ticket.Id);
                Require(!natural.StagedSource && advance.StagedSource && refund.StagedSource &&
                    naturalCut.SequenceEqual(advance.SaveState()) && naturalCut.SequenceEqual(refund.SaveState()),
                    "Authored paid situation differs from the natural state.");
                foreach (var game in new[] { natural, advance, refund })
                {
                    for (int seat = 0; seat < game.SeatCount; seat++)
                    {
                        var seen = game.View(seat);
                        int rival = game.FoundingId(1 - seat);
                        Require(seen.ReportedContact(rival) == null && seen.Layout.Structures.Any(x => x.Id == rival) &&
                            seen.Layout.SameDeposits(natural.View(seat).Layout) &&
                            seen.Remaining.SequenceEqual(natural.View(seat).Remaining) &&
                            seen.SurveyTicks.SequenceEqual(natural.View(seat).SurveyTicks),
                            "A stale headquarters became a live contact, or a seat lost its memory.");
                    }
                    int stock = game.View(0).Stock;
                    Require(stock >= ticket.Alloy && !game.Apply(0, train) && !game.Apply(1, undo) &&
                        Home(game).Jobs.Single().Equals(ticket) && Home(game).QueueTicks == ticket.Duration &&
                        RidgeRecruitment.From(game.View(0)).Queued == 1 && game.View(0).Stock == stock,
                        "The paid queue lost ownership, debit, reservation or timer after restore.");
                    var worker = game.View(0).ReportedContact(gatherer)!;
                    Order(game, 0, new Directive(Maneuver.Gather, contender, worker.NodeId, flags:OrderFlags.Direct));
                    var rivalCrew = game.View(0).ReportedContact(contender)!;
                    Require(worker.State == Work.Gather && rivalCrew.NodeId == worker.NodeId &&
                        (rivalCrew.TargetX, rivalCrew.TargetY) != (worker.TargetX, worker.TargetY),
                        "A second crew displaced the occupied pickup.");
                }
                int held = refund.View(0).Stock;
                Require(refund.Apply(0, undo) && !refund.Apply(0, undo) && refund.View(0).Stock == held + ticket.Alloy &&
                    refund.Apply(0, train) && Home(refund).Jobs.Single().Id != ticket.Id &&
                    refund.View(0).Stock == held && Home(advance).Jobs.Single().Id == ticket.Id,
                    "A cancelled claim failed to release exactly once or changed its sibling.");
                advance.Step();
                natural.Step();
                Require(Home(advance).QueueTicks == ticket.Duration - 1 && advance.Tick == refund.Tick + 1 &&
                    advance.SaveState().SequenceEqual(natural.SaveState()), "Authored work diverged on the next tick.");
                ObserveOutcome("authored-gather-commission-and-refund", new
                {
                    Tick = advance.Tick, RefundTick = refund.Tick, NaturalStaged = natural.StagedSource,
                    AuthoredStaged = advance.StagedSource, PaidTicket = ticket.Id, RebookedTicket = Home(refund).Jobs.Single().Id
                }, caseId);
                // One simultaneous host drawing. Its two allied seats can
                // see and direct one another, never the hostile third seat.
                var trio = MatchFixtures.Create(3, teamSize:2, sight:true, control:true);
                var deployment = trio.Deployment!;
                static void CheckOpeningKnowledge(Duel source, MatchRecording recorder, bool staged)
                {
                    Require(source.Tick == 0 && source.Revision == 0 && source.StagedSource == staged,
                        "Opening knowledge control missed tick zero, revision zero or its source origin.");
                    var bytes = recorder.Capture().Encode();
                    Require(bytes.SequenceEqual(recorder.Freeze().Export().Encode()),
                        "Author terrain changed the independently exported recording.");
                    var cut = RecordedMatch.Read(bytes, source.Scale, out var terrain, source.Config);
                    var window = cut.Timeline.Knowledge;
                    Require(cut.StartTick == 0 && cut.EndTick == 0 && cut.InputCount == 0 && cut.Staged == staged,
                        "Opening knowledge round trip changed the archive origin or cursor.");
                    if (staged)
                        Require(window.WindowBytes > 0 && window.At(0) != null &&
                            window.SameWindow(MatchKnowledge.Window(source, cut.Marks[0])),
                            "A staged tick-zero opening discarded its legal knowledge window.");
                    else
                        Require(window.WindowBytes == 0 && window.At(0) == null,
                            "A virgin opening no longer re-derives its initial knowledge.");
                    var cold = cut.Open(0, 0).VerifiedGame;
                    var shared = cut.Timeline.Open(cut.Timeline.End, terrain).VerifiedGame;
                    Require(terrain != null && ReferenceEquals(shared.CheckpointSurvey, terrain.Survey) &&
                        !ReferenceEquals(cold.CheckpointSurvey, shared.CheckpointSurvey),
                        "Opening terrain was not reused by a separate cursor.");
                    VerifyEquivalent("tick-zero opening", source, cold);
                    VerifyEquivalent("tick-zero opening with shared terrain", cold, shared);
                    var sibling = RecordedMatch.Read(bytes, source.Scale, out var repeated, source.Config,
                        openingTerrain:source.CheckpointTerrain);
                    var restored = sibling.Timeline.Open(sibling.Timeline.End, repeated).VerifiedGame;
                    Require(repeated != null && ReferenceEquals(repeated.Survey, source.CheckpointSurvey) &&
                        !ReferenceEquals(repeated, source.CheckpointTerrain) && bytes.SequenceEqual(sibling.Encode()),
                        "Sibling archive lost verified geography or retained the live private map.");
                    VerifyEquivalent("warm archive and cold opening", cold, restored);
                }
                static Duel Begin(Duel game)
                {
                    for (int i = 0; i < game.SeatCount; ++i)
                        Order(game, i, new Directive(Maneuver.Commit, 1));
                    if (game.StagedSource)
                    {
                        var rebased = game.CaptureCheckpoint().Restore();
                        rebased.RestoreKnowledge(game.CaptureKnowledge());
                        using var recorder = rebased.Record();
                        CheckOpeningKnowledge(rebased, recorder, staged:true);
                    }
                    game.Step();
                    return game;
                }
                Record(trio, openingTerrain: deployment.Map);
                CheckOpeningKnowledge(trio, trio.Recording!, staged:false);
                Begin(trio);
                var trioInputs = Inputs(trio, null, 3);
                Reject<ArgumentException>(() => Inputs(trio, 0, 3), "Roster accepted a paired draw.");
                int authoredCount = 0;
                Duel Team()
                {
                    ++authoredCount;
                    return Begin(Staged(new Duel(deployment)));
                }
                var shared = new Situation("r55/shared-controls", 1, Origin.Authored);
                var branch = shared.Fork(trioInputs, Team);
                var third = branch.View(2);
                Require(trio.Tick == 1 && trio.AllActiveSeatsReady && !branch.Participants.Paired &&
                    branch.Participants.SameAs(trio.Participants) && branch.SeatCount == 3 &&
                    branch.CheckpointTerrain.SameDeposits(deployment.Map) &&
                    branch.View(0).SightMask == 3 && branch.View(1).ControlMask == 3 &&
                    third.SightMask == 4 && third.ControlMask == 4 && third.HomeFor(0) < 0 &&
                    trio.SaveState().SequenceEqual(branch.SaveState()), "Lost ordered participants or leaked allied grants.");
                Reject<InvalidOperationException>(() => shared.Opening(branch), "Roster borrowed paired suggestions.");
                var noGrants = new RidgeRoster(MatchFixtures.People(3, teamSize:2, sight:true));
                var changedHost = new RidgeDeployment(noGrants, deployment.Map, deployment.Config);
                Reject<InvalidDataException>(() => new Situation("r55/wrong-grant", 1, Origin.Authored)
                    .Fork(trioInputs, () => Begin(Staged(new Duel(changedHost)))), "Lost a control grant without invalidation.");
                var misplaced = MatchFixtures.People(3);
                (misplaced[0], misplaced[1]) = (misplaced[1], misplaced[0]);
                Reject<ArgumentException>(() => new RidgeRoster(misplaced), "Accepted reordered seat identities.");
                branch.Step();
                trio.Step();
                var warm = shared.Fork(trioInputs, Team);
                Require(authoredCount == 1 && warm.Tick == 1 && branch.Tick == 2 &&
                    branch.SaveState().SequenceEqual(trio.SaveState()) && warm.View(1).ControlMask == 3,
                    "Warm roster reuse rebuilt the prefix or retained mutable branch state.");
                ObserveOutcome("three-seat-grant-and-step", new
                {
                    Seats = branch.SeatCount, Tick = branch.Tick, ForkTick = warm.Tick, Builds = authoredCount,
                    AllyControl = warm.View(1).ControlMask, ThirdControl = third.ControlMask
                }, caseId);
                Console.WriteLine("PASS situation exact private host, roster, ordered permissions and warm three-seat isolation");
                Console.WriteLine("PASS situation paid timer, reservation, owner, knowledge, isolated cancellation, stale refusal, regeneration and origin");
            }
        }

        internal static void SituationChecks() => Situation.Check();
    }
}
