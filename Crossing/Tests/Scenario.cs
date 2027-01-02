#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    // One scope per case, including all seats and paired counterfactuals.
    // Only the checks assemblies compile fixture and failure operations.
    internal sealed partial class Scenario
    {
        private sealed class Trace
        {
            internal readonly Duel Game;
            internal readonly MatchRecording Capture;
            internal readonly string Origin;
            internal readonly RidgeMap? OwnedOpeningTerrain;
            internal RecordedMatch? Sealed;
            internal RecordedMatch? VerifiedSetup;
            internal RidgeMap? VerifiedTerrain;
            internal string? OpeningCaller;
            // Only this recorder may reuse its replay. Compare all encoded
            // inputs, marks and knowledge again at the last consumer.
            internal byte[]? ReplayedDigest;
            internal RecordedMatch Snapshot() => VerifiedTerrain == null
                ? Capture.Capture() : Capture.Freeze().Export(VerifiedTerrain);
            internal bool Replayed(RecordedMatch history) =>
                ReferenceEquals(history, VerifiedSetup) || (ReplayedDigest != null &&
                    SHA256.HashData(history.Encode()).AsSpan().SequenceEqual(ReplayedDigest));
            internal Exception? Error;
            internal Trace(Duel game, MatchRecording capture, string origin, RidgeMap? ownedOpeningTerrain = null)
            { Game = game; Capture = capture; Origin = origin; OwnedOpeningTerrain = ownedOpeningTerrain; }

            internal void Seal()
            {
                if (Sealed != null) return;
                try
                {
                    Sealed = Snapshot();
                    // An actor lease can end before suite verification. Compare
                    // its last live seat reports while the owner still exists.
                    Situation.CheckResult(Game, Capture, Sealed);
                }
                catch (Exception e) { Error = e; }
            }
        }

        private static readonly AsyncLocal<Scenario?> current = new();
        private static readonly AsyncLocal<ScenarioRecent?> isolatedProgress = new();
        private readonly string name, reproduce;
        private readonly string? suite;
        private string? family;
        private static readonly AsyncLocal<Action<string, string>?> completed = new();
        private NativeCapture? native;
        private bool manualSources, indexOpenings;
        private Situation.OriginalOpenings? originals;
        private readonly List<Trace> matches = new();
        private readonly List<Trace> explicitRecordings = new();
        private readonly List<string> privateHosts = new();
        private readonly string? output;
        private ScenarioRecent? recent;
        private readonly bool quiet;
        private static string DefaultReproduction => current.Value?.reproduce ?? "Tools/scenario.sh suite RIDGE_FOCUS";

        internal const string CaseRecordingDirectory = "CROSSING_CASE_RECORD_DIR";

        internal static bool OwnsRecordingRoot(string root) => Path.IsPathFullyQualified(root) &&
            string.Equals(root, Environment.GetEnvironmentVariable(CaseRecordingDirectory), StringComparison.Ordinal);

        private Scenario(string title, string replay, string? destination, bool silent, string? key)
        {
            name = title;
            suite = key;
            reproduce = replay;
            output = destination;
            quiet = silent;
        }

        // Negative controls own their capture roots, failures and selectors.
        // An unexpected exception still reaches the enclosing suite.
        internal static void Isolated(Action test, bool observeRecording = false)
        {
            var outer = current.Value;
            var previous = isolatedProgress.Value;
            // A detached case owns its recorder. It can report bounded
            // progress without publishing a trace into the parent journal.
            isolatedProgress.Value = observeRecording ? outer?.recent : null;
            current.Value = null;
            try { test(); }
            finally
            {
                current.Value = outer;
                isolatedProgress.Value = previous;
            }
        }

        // Codec and boundary checks deliberately operate raw recorders and
        // sometimes exhaust them. Keep their streams for failure evidence
        // only. They still own disposal and their original success conditions.
        internal static void Closing(Duel game, MatchRecording recording)
        {
            var active = current.Value;
            if (active?.suite == null || Checks.Resolve(active.suite).Recording != Checks.Policy.ExplicitRecorder ||
                active.matches.Any(t => t.Capture == recording)) return;
            var trace = new Trace(game, recording, "explicit recorder");
            trace.Seal();
            active.explicitRecordings.Add(trace);
        }

        // These suites own isolated directories and restore their environment
        // before the failure reaches Run. Never search a player library.
        internal static void AttachHostEvidence(string directory)
        {
            if (current.Value is Scenario active && active.suite != null &&
                Checks.Resolve(active.suite).Recording == Checks.Policy.PrivateHost)
                active.privateHosts.Add(directory);
        }

        // A renamed probe can retain its original identity in failure bundles.
        internal static void Probe(Action test, string? recordedName = null)
        {
            if (current.Value == null) test();
            else Run(recordedName ?? test.Method.Name, test, DefaultReproduction);
        }

        internal static bool RunCase(string owner, Checks.Family item)
        {
            if (current.Value?.suite != owner) return false;
            // Failure bundles identify the original probe as well as the scoped retry.
            Run(item.ProbeTitle ?? item.Name, item.Test, DefaultReproduction, ownedCase: item.Name,
                originals: Situation.LoadOriginals(owner, item.Name));
            return true;
        }

        internal static void Run(Action test) => Run(test.Method.Name, test, DefaultReproduction);

        internal static void Run(string title, Action test, string replay, string? destination = null, bool silent = false,
            Action<int,int>? verification = null, string? ownedCase = null, Situation.OriginalOpenings? originals = null)
        {
            var outer = current.Value;
            // Only the actual registered delegate can establish a rerun target.
            // Nested probes inherit it. Text supplied for diagnostics has no authority.
            string? key = Array.Find(Checks.Suites, item => item.Key == title && item.Test == test)?.Key;
            var scope = new Scenario(title, replay, destination ?? outer?.output ?? outer?.native?.Original, silent || outer?.quiet == true,
                key ?? outer?.suite)
            {
                // These probes take ownership of the recorder immediately
                // after shared deployment. Observe the original streams.
                family = key == null ? ownedCase ?? outer?.family : null,
                reportVerification = verification,
                // Nested probes share their case's recordings. A new case
                // never inherits another case's.
                originals = originals ?? (ownedCase == null ? outer?.originals : null),
                manualSources = test == DuelChecks.ScenarioScriptChecks || test == DuelChecks.ReplayWatchChecks ||
                    test == DuelChecks.MatchLibraryChecks,
                indexOpenings = ownedCase != null &&
                    Environment.GetEnvironmentVariable(Situation.IndexPreparationOpenings) == "1"
            };
            var ownedRecent = outer == null && key != null ? ScenarioRecent.Open() : null;
            scope.recent = outer?.recent ?? ownedRecent;
            current.Value = scope;
            try
            {
                if (key == null) scope.native = outer?.native;
                // Drill stores a separate format. The save-host checks own
                // their isolated player and developer directories themselves.
                else if (Checks.Resolve(key).Recording == Checks.Policy.Host)
                    scope.native = new NativeCapture();
                if (key != null && Checks.Resolve(key).Families == null &&
                    !Checks.OfficialSuites.Split(' ').Contains(key)) scope.direct = new();
                test();
                if (ownedCase != null || originals != null) scope.originals?.RequireConsumed();
                using var timing = TimingVerification();
                scope.Finish();
                if (key != null)
                {
                    scope.native?.PublishEvidence();
                    scope.PublishDirect(key, test);
                }
                if (scope.suite != null) completed.Value?.Invoke(scope.suite, title);
            }
            catch (Exception error)
            {
                // RunProbes reports every failing child. Do not hide its exact
                // tick behind a second, empty parent failure.
                if (error is AggregateException group && group.InnerExceptions.Count > 0 &&
                    group.InnerExceptions.All(e => e.Data.Contains("ScenarioFolder")))
                    error.Data["ScenarioFolder"] = group.InnerExceptions[0].Data["ScenarioFolder"];
                if (!error.Data.Contains("ScenarioFolder"))
                {
                    if (!scope.quiet && (ownedCase != null || key != null))
                        ReportPrimaryFailure(error, scope.suite, scope.family, Console.Error);
                    scope.Failed(error);
                }
                throw;
            }
            finally
            {
                using var timing = TimingVerification();
                ownedRecent?.Stop();
                foreach (var trace in scope.matches) trace.Capture.Dispose();
                current.Value = outer;
                if (key != null) scope.native?.Dispose();
            }
        }

        internal static void ReportPrimaryFailure(Exception error, string? suite, string? family, TextWriter output)
        {
            const string marker = "SCENARIO_PRIMARY_FAILURE";
            if (error.Data.Contains(marker)) return;
            error.Data[marker] = true;
            try
            {
                output.WriteLine(marker + " " + JsonSerializer.Serialize(new
                {
                    schema = 2, suite, family, reason = error.GetType().Name,
                    assertion = DiagnosticLine(error.Data["Expected"] as string),
                    failingTick = (error.Data["Match"] as Duel)?.Tick,
                    message = DiagnosticLine(error.Message)
                }));
                output.Flush();
            }
            catch (IOException) { /* Preserve the original failure if diagnostics are unavailable. */ }

            static string? DiagnosticLine(string? value)
            {
                if (string.IsNullOrWhiteSpace(value)) return null;
                var line = value.AsSpan();
                int newline = line.IndexOfAny('\r', '\n');
                if (newline >= 0) line = line[..newline];
                // State details and source paths remain in private evidence.
                if (line.IsEmpty || line.IndexOfAny('/', '\\') >= 0) return null;
                foreach (char item in line)
                    if (char.IsControl(item)) return null;
                return line[..Math.Min(line.Length, 240)].ToString();
            }
        }

        internal static void Rerun(string key, string title, string? family,
            DuelChecks.OpeningDeliveryReplay? replay = null)
        {
            var prior = completed.Value;
            bool reached = false;
            completed.Value = (suite, name) => reached |= key == suite && title == name;
            try
            {
                if (family == null) Checks.Suite(key, recordedControls: true);
                else Checks.RepeatCase(key, family, replay);
                if (!reached) throw new InvalidDataException("The suite no longer exercises the failed case.");
            }
            finally { completed.Value = prior; }
        }

        // The test assembly isolates each child capture. Production launches
        // still use the host's ordinary private recording and rotation path.
        internal static Action<string> RouteNativeCapture(ProcessStartInfo launch, Action<string> status, bool requireCompletion = false) =>
            current.Value?.native?.Route(launch, status, requireCompletion) ?? status;

        internal sealed class NativeCapture : IDisposable
        {
            private sealed class ChildCapture
            {
                internal readonly string Folder;
                internal bool ExpectCompletion;
                internal ChildCapture(string folder, bool requireCompletion)
                {
                    Folder = folder;
                    ExpectCompletion = requireCompletion;
                }
            }

            internal readonly string Original = Home;
            private readonly bool ownedCase;
            private readonly string folder;
            private readonly List<ChildCapture> children = new();
            private const string Root = DuelSession.DeveloperRecordingDirectory;
            private readonly string? previous = Environment.GetEnvironmentVariable(Root);

            internal NativeCapture()
            {
                ownedCase = OwnsRecordingRoot(Original);
                folder = DirectoryFor(Path.Combine(DirectoryFor(Original), "hosts-" + Guid.NewGuid().ToString("N")));
                Environment.SetEnvironmentVariable(Root, folder);
            }

            internal Action<string> Route(ProcessStartInfo launch, Action<string> status, bool requireCompletion = false)
            {
                if (!launch.Environment.TryGetValue(Root, out string? targetRoot) ||
                    !string.Equals(targetRoot, folder, StringComparison.Ordinal)) return status;
                string target = DirectoryFor(Path.Combine(folder, "host-" + Guid.NewGuid().ToString("N")));
                var child = new ChildCapture(target, requireCompletion);
                lock (children) children.Add(child);
                launch.Environment[Root] = target;
                return line =>
                {
                    if (line == DuelSession.CaptureSaved) Volatile.Write(ref child.ExpectCompletion, true);
                    status(line);
                };
            }

            private ChildCapture[] Children()
            {
                lock (children) return children.ToArray();
            }

            internal void PublishEvidence()
            {
                if (!ownedCase) return;
                var declarations = new List<string>();
                foreach (var child in Children())
                {
                    string[] histories = Histories(child.Folder);
                    if (histories.Length > 1 || Volatile.Read(ref child.ExpectCompletion) &&
                        (histories.Length != 1 || Part(histories[0]) != "completed"))
                        throw new InvalidDataException("Missing or duplicate required native recording.");
                    foreach (string history in histories) DeclareHistory(Original, history, declarations);
                }
                if (Histories(folder).Length != 0)
                    throw new InvalidDataException("Native case recording has no child owner.");
                foreach (string declaration in declarations) Console.WriteLine(declaration);
            }

            // The paired-host check intentionally rotates a separate private
            // store. Capture only its verified controls before that store closes.
            internal static void PublishPrivateRounds(string output, string root)
            {
                if (!OwnsRecordingRoot(output)) return;
                string controls = Path.Combine(root, "controls");
                string[] pair = PublishedHistories(root, "completed");
                if (pair.Length != 2) throw new InvalidDataException("Missing paired host results.");
                string solo = PublishedHistories(controls, "completed").Single();
                string interrupted = PublishedHistories(controls, "failed").Single();
                var declarations = new List<string>();
                string target = DirectoryFor(Path.Combine(output, "hosts-" + Guid.NewGuid().ToString("N")));
                foreach (string source in pair.Append(solo).Append(interrupted))
                {
                    string child = DirectoryFor(Path.Combine(target, "host-" + Guid.NewGuid().ToString("N")));
                    string destination = Path.Combine(DirectoryFor(Path.Combine(child, Part(source))), Path.GetFileName(source));
                    Copy(source, destination);
                    if (Part(source) == "failed")
                        Copy(Path.ChangeExtension(source, ".txt"), Path.ChangeExtension(destination, ".txt"));
                    DeclareHistory(output, destination, declarations);
                }
                foreach (string line in declarations) Console.WriteLine(line);

                static void Copy(string source, string destination)
                {
                    if (new FileInfo(source).LinkTarget != null)
                        throw new InvalidDataException("Substituted paired recording.");
                    File.Copy(source, destination);
                    if (!Read(source).AsSpan().SequenceEqual(Read(destination)))
                        throw new InvalidDataException("Changed paired recording.");
                }
            }

            private static void DeclareHistory(string output, string history, List<string> declarations)
            {
                bool interrupted = Part(history) == "failed";
                Declare(history, IsChain(history), interrupted);
                if (interrupted) Declare(Path.ChangeExtension(history, ".txt"), false, false);

                void Declare(string path, bool chain, bool incomplete)
                {
                    var file = new FileInfo(path);
                    if (file.LinkTarget != null || !file.Exists)
                        throw new InvalidDataException("Missing or substituted native recording evidence.");
                    using var input = file.OpenRead();
                    long bytes = input.Length;
                    if (bytes <= 0) throw new InvalidDataException("Empty native recording evidence.");
                    byte[] digest = MatchChain.Digest(input, bytes);
                    if (chain)
                    {
                        input.Position = 0;
                        VerifyPublishedChain(input, incomplete);
                        input.Position = 0;
                        if (!MatchChain.Digest(input, bytes).AsSpan().SequenceEqual(digest))
                            throw new InvalidDataException("Changed native match chain.");
                    }
                    if (input.Length != bytes)
                        throw new InvalidDataException("Changed native recording evidence.");
                    string relative = Path.GetRelativePath(output, path).Replace(Path.DirectorySeparatorChar, '/');
                    declarations.Add($"HOST_EVIDENCE {relative} {Convert.ToHexString(digest)} {bytes.ToString(CultureInfo.InvariantCulture)}");
                }
            }

            internal static string Part(string path) => Path.GetFileName(Path.GetDirectoryName(path))!;

            internal static bool IsChain(string path) => Path.GetExtension(path) == ".rcmc";

            internal static MatchChain.Result VerifyPublishedChain(Stream input, bool interrupted)
            {
                long bytes = input.Length;
                var proof = MatchChain.Open(input, RidgeScale.Default, recover: interrupted);
                // A published interruption identifies its exact committed cut.
                // A raw producer spool can also contain a torn frame.
                if (proof.Complete == interrupted || input.Length != bytes ||
                    interrupted && proof.PrefixBytes != bytes)
                    throw new InvalidDataException("Native match chain does not match its published status or exact cut.");
                return proof;
            }

            internal static MatchChain.Result CopyPublishedChain(string source, string destination, bool interrupted)
            {
                using var input = MatchChain.OpenPrefix(source);
                long bytes = input.Length;
                byte[] digest = MatchChain.Digest(input, bytes);
                input.Position = 0;
                var proof = VerifyPublishedChain(input, interrupted);
                input.Position = 0;
                MatchLibrary.WriteNew(destination, bytes, MatchLibrary.Available(Path.GetDirectoryName(destination)!), writer =>
                {
                    MatchChain.CopyChecked(input, writer, bytes, digest);
                    if (input.Length != bytes) throw new InvalidDataException("Changed native match chain.");
                });
                return proof;
            }

            internal static string[] PublishedHistories(string root, string part)
            {
                var directory = new DirectoryInfo(Path.Combine(root, part));
                if (new DirectoryInfo(root).LinkTarget != null || directory.LinkTarget != null || !directory.Exists)
                    return Array.Empty<string>();
                return directory.GetFiles("host-*")
                    .Where(f => f.LinkTarget == null && (f.Extension is ".rcm" or ".rcmc") &&
                        Guid.TryParseExact(Path.GetFileNameWithoutExtension(f.Name)[5..], "N", out _))
                    .OrderByDescending(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.Ordinal)
                    .Select(f => f.FullName).ToArray();
            }

            internal string[] Histories() => new[] { folder }.Concat(Children().Select(child => child.Folder))
                .SelectMany(Histories).OrderByDescending(File.GetLastWriteTimeUtc)
                .ThenBy(path => path, StringComparer.Ordinal).ToArray();

            internal static string[] Histories(string folder) => new[] { "completed", "failed" }
                .SelectMany(part => PublishedHistories(folder, part))
                .OrderByDescending(File.GetLastWriteTimeUtc).ThenBy(path => path, StringComparer.Ordinal).ToArray();

            public void Dispose()
            {
                Environment.SetEnvironmentVariable(Root, previous);
                // The worker's verifier and its retry/reconciliation readers
                // are the last consumers of this case's required evidence.
                if (ownedCase) return;
                try
                {
                    // Publish optional diagnostics into the caller's original
                    // directory only after the test has consumed its captures.
                    DirectoryInfo? completed = null;
                    foreach (string source in Histories())
                    {
                        string part = Part(source);
                        bool interrupted = part == "failed";
                        string note = Path.ChangeExtension(source, ".txt");
                        if (interrupted && (!File.Exists(note) || new FileInfo(note).LinkTarget != null))
                            throw new InvalidDataException("Missing failed native recording companion.");
                        var targetFolder = new DirectoryInfo(DirectoryFor(Path.Combine(Original, part)));
                        string target = Path.Combine(targetFolder.FullName, Path.GetFileName(source));
                        if (IsChain(source)) CopyPublishedChain(source, target, interrupted);
                        else
                        {
                            if (!interrupted && completed == null) RecordedMatch.Read(Read(source));
                            File.Move(source, target);
                        }
                        if (interrupted) File.Move(note, Path.ChangeExtension(target, ".txt"));
                        if (IsChain(source)) File.Delete(source);
                        if (!interrupted) completed = targetFolder;
                    }
                    if (completed != null) HostRecordings.RotateCompleted(completed);
                    foreach (string capture in Children().Select(child => child.Folder).Append(folder))
                    {
                        foreach (string part in new[] { "completed", "failed", "chains" })
                        {
                            string directory = Path.Combine(capture, part);
                            if (Directory.Exists(directory) && new DirectoryInfo(directory).LinkTarget == null &&
                                !Directory.EnumerateFileSystemEntries(directory).Any())
                                Directory.Delete(directory);
                        }
                        if (!Directory.EnumerateFileSystemEntries(capture).Any()) Directory.Delete(capture);
                    }
                }
                catch (Exception e) { Console.Error.WriteLine($"Unfiled host evidence in {folder}. {e.Message}"); }
            }
        }

        private static Duel Track(Duel game, string origin, int? snapshotEvery = null, int? fingerprintEvery = null,
            RidgeMap? openingTerrain = null, string? openingCaller = null)
        {
            if (current.Value is Scenario active && !active.manualSources)
            {
                var capture = game.Record(snapshotEvery ?? HostRecordings.SnapshotEvery, fingerprintEvery ?? HostRecordings.FingerprintEvery);
                // This recorder starts at this game's current checkpoint.
                // Keep only immutable survey and deposit inputs for its final
                // replay, without pinning occupied terrain or seat knowledge.
                active.matches.Add(new Trace(game, capture, origin, game.CheckpointTerrain.DepositGround())
                    { VerifiedTerrain = openingTerrain, OpeningCaller = openingCaller });
                if (active.recent != null) capture.ObserveRecent(active.recent);
            }
            return game;
        }

        // A case can own its recorder when it needs a specific cadence or a
        // midpoint fork. Keep that same stream for automatic failure evidence.
        internal static MatchRecording Record(Duel game, int? snapshotEvery = null,
            int? fingerprintEvery = null, bool watch = false, int? seed = null,
            [CallerMemberName] string origin = "", RidgeMap? openingTerrain = null)
        {
            var recording = game.Record(snapshotEvery ?? HostRecordings.SnapshotEvery,
                fingerprintEvery ?? HostRecordings.FingerprintEvery, watch, seed);
            return Register(game, recording, origin, openingTerrain?.DepositGround());
        }

        private static MatchRecording Register(Duel game, MatchRecording recording, string origin, RidgeMap? verifiedTerrain = null)
        {
            if (current.Value is Scenario active)
            {
                var trace = new Trace(game, recording, origin) { VerifiedTerrain = verifiedTerrain };
                active.matches.Add(trace);
                recording.OnClose = trace.Seal;
                if (active.recent != null) recording.ObserveRecent(active.recent);
            }
            else if (isolatedProgress.Value is ScenarioRecent sink) recording.ObserveRecent(sink);
            return recording;
        }

        // Use the production survey and Admin defaults. A qualifying case
        // reopens its original world instead of drawing one. Terrain that
        // already has private deposits keeps them.
        internal static Duel Open(Arena map, Side first, Side second, RidgeConfig? config = null, bool solo = false,
            RidgeMap? survey = null, int deployments = 0, bool freePlacement = true,
            [CallerMemberName] string origin = "", [CallerFilePath] string source = "")
        {
            var scope = current.Value;
            string? caller = (scope?.indexOpenings == true || scope?.originals != null) &&
                survey?.HasPrivateDeposits != true ? Path.GetFileName(source) + "/" + origin : null;
            var game = scope is { originals: { } recorded, manualSources: false } && caller != null
                ? recorded.Open(map, first, second, config, solo, survey, deployments, freePlacement, caller)
                : new Duel(map, first, second, config, solo, survey, deployments, freePlacement);
            return Track(game, origin, openingCaller:caller);
        }

        internal static Duel Staged(Duel game, [CallerMemberName] string origin = "")
        {
            game.MarkStagedFixture();
            return Track(game, origin);
        }

        internal static void Audience(Duel game)
        {
            using var edit = new Edit(game);
            game.OpenAudience();
        }

        internal static RidgeWatch Watch(Side west, RidgeConfig config, RidgeMap map, int starts,
            bool freePlacement = true, int speed = RidgeWatch.Minimum,
            [CallerMemberName] string origin = "")
        {
            var watch = new RidgeWatch(west, config, map, starts, freePlacement) { SpeedTenths = speed };
            Track(watch.WatchFixture, origin);
            return watch;
        }

        internal static Duel Fork(RecordedMatch source, int tick, int applied = -1, [CallerMemberName] string origin = "",
            RidgeMap? openingTerrain = null)
        {
            var ground = openingTerrain?.DepositGround();
            var cursor = source.Timeline.Open(source.Timeline.At(tick, applied), ground);
            return Track(cursor.VerifiedGame, origin, openingTerrain: ground);
        }

        // Seal the input immediately before a fixture can replace the state.
        // The replay must still reach that position correctly on its own.
        internal readonly struct Edit : IDisposable
        {
            private readonly Duel game;
            private readonly MatchRecording? capture;
            private readonly MatchTimeline? preceding;
            private readonly int tick;
            private readonly TimingFixtureScope timing;
            internal Edit(Duel game)
            {
                this.game = game;
                tick = game.Tick;
                capture = game.Recording;
                preceding = null;
                timing = TimingFixture(game);
                try
                {
                    if (capture != null && capture.EditDepth++ == 0)
                    {
                        capture.BeforeFixture();
                        // A step inside the edit can append a scheduled mark. Pin
                        // the live cut now and expand it only for a clock jump.
                        preceding = capture.LastValidPrefix();
                    }
                    // Even a recorder opened inside this edit sees a staged origin.
                    game.MarkStagedFixture(capture?.SourceSeed);
                }
                catch
                {
                    timing.Dispose();
                    throw;
                }
            }
            public void Dispose()
            {
                try
                {
                    if (capture == null || --capture.EditDepth > 0) return;
                    if (tick == game.Tick) { capture.Staged(); return; }
                    // A staged jump in time is a new starting position. Keep the
                    // old segment independently replayable, without invented steps.
                    var recording = capture;
                    var previous = current.Value?.matches.Find(t => t.Capture == recording);
                    if (previous == null) throw new InvalidOperationException("Use a separate origin when staging the clock.");
                    previous.Sealed = preceding!.Export();
                    capture.Dispose();
                    Staged(game, previous.Origin);
                }
                finally { timing.Dispose(); }
            }
        }

        internal static void Advance(Duel game, int ticks)
        {
            for (int i = 0; i < ticks; ++i) game.Step();
        }

        internal static void Order(Duel game, int seat, Directive order)
        {
            if (!game.Apply(seat, order))
                throw new InvalidOperationException($"{game.Map} tick {game.Tick}, seat {seat} rejected " +
                    $"{order.Action} {order.Unit} ({order.X},{order.Y}).");
        }

        internal static void Until(Duel game, int ticks, Func<bool> condition, string reason)
        {
            while (!condition())
            {
                if (ticks-- <= 0 || game.Winner >= 0) throw Timeout(game, reason);
                int before = game.Tick;
                game.Step();
                if (game.Tick == before && !condition()) throw Timeout(game, reason);
            }
        }

        internal static Exception Assertion(string message, string? predicate)
        {
            var error = new InvalidOperationException(message);
            error.Data["Expected"] = predicate ?? message;
            error.Data["Actual"] = false;
            return error;
        }

        internal static Exception Timeout(Duel game, string expected)
        {
            var states = Enumerable.Range(0, game.SeatCount).Select(seat =>
            {
                var view = game.View(seat);
                var lines = view.Units.Where(u => u.Seat == seat && (u.Queued > 0 || u.State == Work.Blocked))
                    .Select(u => $"{u.Kind} #{u.Id} {u.State} queue {u.QueueTicks} paid {u.PaidAlloy}/{u.PaidRare}");
                return $"seat {seat} stock {view.Stock}/{view.Rare} power {view.PowerSupply}/{view.PowerDemand} " + string.Join(", ", lines);
            });
            var error = new InvalidOperationException($"Expected {expected}. Actual {game.Map} tick {game.Tick}, " +
                $"winner {game.Winner}, ready {game.AllActiveSeatsReady}, paused {game.Paused}, " + string.Join(", ", states));
            error.Data["Expected"] = expected;
            error.Data["Match"] = game;
            return error;
        }

        // A diagnostics observer may report a completed prefix. It cannot
        // skip any check, choose the cursor or change the expected end.
        internal static MatchCursor VerifyHistory(RecordedMatch history, Action<int,int>? progress, RidgeMap? verifiedTerrain = null,
            IReadOnlyList<MatchPosition>? stops = null, Action<MatchCursor>? observe = null)
        {
            using var timing = TimingVerification();
            // Only the checked terrain may be shared. Always reconstruct the
            // opening, replay every command and verify every intervening mark.
            var cursor = verifiedTerrain == null ? new MatchCursor(history)
                : history.Timeline.Open(history.Timeline.At(history.StartTick, 0), verifiedTerrain);
            int next=0;
            void Advance(int tick,int applied)
            {
                while (stops != null && next<stops.Count && stops[next].Tick<=tick && stops[next].Applied<=applied)
                {
                    var point=stops[next++];
                    cursor.Advance(point.Tick,point.Applied);
                    observe!(cursor);
                }
                cursor.Advance(tick,applied);
            }
            if (progress == null) Advance(history.EndTick,history.InputCount);
            else
            {
                int end = history.EndTick;
                int through = history.StartTick;
                do
                {
                    through += Math.Min(Duel.Rate, end - through);
                    Advance(through, through == end ? history.InputCount : history.Position(through));
                    progress(cursor.Tick, end);
                } while (through < end);
            }
            if (stops!=null && next!=stops.Count) throw new InvalidDataException("Unverified marker stop.");
            return cursor;
        }

        // A project already asks for a complete replay of the exported file
        // and a separate intermediate restore. Credit only the first replay.
        internal static (RecordedMatch Match, MatchCursor End) ReplayExport(
            Duel live, MatchRecording recording, RidgeMap? openingTerrain)
        {
            using var timing = TimingVerification();
            if (!ReferenceEquals(live.Recording, recording))
                throw new InvalidOperationException("Replay export requires this live game's recorder.");
            var trace = current.Value?.matches.SingleOrDefault(t =>
                ReferenceEquals(t.Capture, recording) && ReferenceEquals(t.Game, live));
            var source = recording.Freeze().Export(openingTerrain ?? live.CheckpointTerrain.DepositGround());
            byte[] bytes = source.Encode();
            var match = RecordedMatch.Read(bytes, live.Scale, out var ground, openingTerrain: openingTerrain);
            var end = VerifyHistory(match, current.Value?.reportVerification, ground);
            if (trace != null) trace.ReplayedDigest = SHA256.HashData(bytes);
            return (match, end);
        }

        private Action<int,int>? reportVerification;
        private void VerifyTrace(RecordedMatch history) => VerifyHistory(history, reportVerification);

        private void Finish(bool publish = true)
        {
            using var timing = TimingVerification();
            if (matches.Count == 0) return;
            string root = output ?? native?.Original ?? Home;
            string directory = Path.Combine(root, "simulator");
            bool required = OwnsRecordingRoot(root);
            var openings = indexOpenings && required && publish ? new List<Situation.OpeningWorld>(matches.Count) : null;
            int staged = 0;
            foreach (var trace in matches)
            {
                try
                {
                    if (trace.Error != null) throw trace.Error;
                    var history = trace.Sealed ?? trace.Snapshot();
                    var terrain=trace.VerifiedTerrain ?? trace.OwnedOpeningTerrain;
                    if (!Situation.VerifyMarkerHistory(trace.Game,trace.Capture,history,reportVerification,terrain) &&
                        !trace.Replayed(history))
                        VerifyHistory(history, reportVerification, terrain);
                    Situation.CheckResult(trace.Game, trace.Capture, history);
                    if (history.Staged) staged++;
                    if (!publish) continue;
                    if (required)
                    {
                        string path=HostRecordings.StoreRequired(directory, history);
                        Situation.BindMarkerHistory(trace.Game,trace.Capture,history,path);
                        if (openings != null)
                        {
                            using var archive = File.OpenRead(path);
                            openings.Add(new Situation.OpeningWorld(Path.GetFileName(path),
                                Convert.ToHexString(SHA256.HashData(archive)),trace.OpeningCaller));
                        }
                    }
                    else HostRecordings.Store(directory, history, false);
                }
                catch (Exception error) { error.Data["Match"] = trace.Game; throw; }
            }
            if (openings != null)
            {
                string key = suite + "." + family;
                string index = Path.Combine(directory,Situation.OpeningIndexName);
                var bytes = Encoding.UTF8.GetBytes(Json(new Situation.OpeningIndex(key,openings.ToArray())));
                Save(index,bytes);
                Console.WriteLine($"SCENARIO_OPENINGS {key} {Hash(bytes)}");
            }
            // The worker reconciles every declaration with its case-owned files.
            if (!quiet)
            {
                string scope = completed.Value == null ? "RECORDED" : "RERUN";
                Console.WriteLine($"{scope} {name} {matches.Count} verified, {staged} staged");
            }
        }

        private void Failed(Exception error)
        {
            if (matches.Count == 0 && suite == null) return;
            var focused = error.Data["Match"] as Duel;
            var ordered = matches.Concat(explicitRecordings).Reverse().OrderByDescending(t => t.Game == focused).ToArray();
            try
            {
                string folder = NewFolder("failed", output ?? native?.Original);
                error.Data["ScenarioFolder"] = folder;
                string[] hosts = native?.Histories() ?? privateHosts.SelectMany(NativeCapture.Histories).ToArray();
                int count = ordered.Length + hosts.Length;
                string replay = suite == null ? reproduce : "Tools/scenario.sh regress " + Quote(folder);
                if (suite == null) Write(folder, "case.json", new { name, reproduce, matches = count });
                else Write(folder, "case.json", new { name, reproduce, suite, family, matches = count, hosts = hosts.Length,
                    // Record the actual case origin separately from the requested runner family.
                    origin = count == 1 && ordered.Length == 1 ? ordered[0].Origin : null,
                    format = 2, build = typeof(Checks).Module.ModuleVersionId, controls = ScenarioCommand.Controls(),
                    expected = error.Data["Expected"] as string, actual = error.Data["Actual"] ?? error.Message, message = error.Message, replay });
                if (count == 0) Write(folder, "failure.json", new { name, failingTick = (int?)null,
                    expected = error.Data["Expected"] as string, actual = error.Data["Actual"] ?? error.Message, message = error.Message, reason = error.GetType().Name, reproduce = replay });
                string At(int index) => index == 0 ? folder : DirectoryFor(Path.Combine(folder, "related-" + index));
                for (int i = 0; i < hosts.Length; i++)
                {
                    string dir = At(focused == null ? i : ordered.Length + i);
                    string source = hosts[i];
                    bool chained = NativeCapture.IsChain(source);
                    string note = Path.ChangeExtension(source, ".txt");
                    bool interrupted = NativeCapture.Part(source) == "failed";
                    if (interrupted && (!File.Exists(note) || new FileInfo(note).LinkTarget != null))
                        throw new InvalidDataException("Missing failed native recording companion.");
                    RecordedMatch history;
                    byte[] bytes;
                    if (chained)
                    {
                        var proof = NativeCapture.CopyPublishedChain(source, Path.Combine(dir, "history.rcmc"), interrupted);
                        history = proof.LastSegment;
                        bytes = history.Encode();
                    }
                    else
                    {
                        bytes = Read(source);
                        history = RecordedMatch.Read(bytes);
                        history.Verify();
                    }
                    Save(Path.Combine(dir, "history.rcm"), bytes);
                    if (interrupted) Save(Path.Combine(dir, "history.txt"), Read(note, 1 << 20));
                    Diagnose(dir, history, null, name + (chained ? " · host chain terminal segment" : " · host history"), error, replay,
                        error.Data["Expected"] as string, announce:false, related:true);
                }
                for (int i=0; i<ordered.Length; ++i)
                {
                    string dir = At(focused == null ? hosts.Length + i : i);
                    var trace = ordered[i];
                    Preserve(dir, trace.Game, trace.Capture, name + " · " + trace.Origin,
                        error, replay, suite == null && i == 0 && !quiet, trace.Sealed, verify:history =>
                        {
                            if (!Situation.VerifyMarkerHistory(trace.Game,trace.Capture,history,reportVerification,
                                trace.VerifiedTerrain ?? trace.OwnedOpeningTerrain)) VerifyTrace(history);
                        },
                        related:focused != null ? trace.Game != focused :
                            count != 1 || native != null || privateHosts.Count != 0);
                }
                if (suite != null)
                {
                    ScenarioCommand.Pin(folder, count);
                    if (!quiet) Console.Error.WriteLine($"Retained {name}, {hosts.Length} host and {ordered.Length} managed histories\n{replay}" +
                        (ScenarioCommand.Native(suite) ? " --allow-native 1" : ""));
                }
            }
            catch (Exception storage)
            {
                // Never replace the actual failed assertion with a file error.
                Console.Error.WriteLine("Could not retain complete scenario evidence. " + storage.Message);
            }
        }

        internal static void Preserve(string folder, Duel game, MatchRecording capture, string title,
            Exception error, string reproduce, bool announce = true, RecordedMatch? recorded = null, Action<RecordedMatch>? verify = null, bool related = false)
        {
            RecordedMatch? attempt = null;
            RecordedMatch history;
            try
            {
                attempt = recorded ?? capture.Capture();
                if (verify == null) attempt.Verify(); else verify(attempt);
                history = attempt;
            }
            catch (Exception problem)
            {
                Write(folder, "divergence.json", new { problem.Message, capture.Error, game.Tick, capture.InputCount });
                if (attempt != null) Save(Path.Combine(folder, "attempt.rcm"), attempt.Encode());
                history = capture.LastValid();
                // A divergence at a periodic fingerprint also invalidates that
                // mark. Locate the last prefix reproducible from the very start.
                history = history.VerifiedPrefix();
            }
            string path=Path.Combine(folder,"history.rcm");
            Save(path,history.Encode());
            // A failed recorder may have fallen back to a separately
            // verified valid prefix. Only that retained recording can own
            // observations; recheck it once if the attempted one diverged.
            try
            {
                Situation.VerifyMarkerHistory(game,capture,history,null,null);
                Situation.BindMarkerHistory(game,capture,history,path);
            }
            catch (Exception markerError) when (markerError is InvalidDataException or InvalidOperationException or ArgumentException)
            { Console.Error.WriteLine("Could not verify failed-history markers: "+markerError.Message); }
            Diagnose(folder, history, game, title, error, reproduce, error.Data["Expected"] as string, announce, attempt, related);
        }
    }
}
