#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static string PhysicalRoot(string folder) => PhysicalFolder(new DirectoryInfo(folder));

        internal static void PublishedHostChain(string executable)
        {
            var temporary = Directory.CreateTempSubdirectory("crossing-published-chain-");
            string root = PhysicalFolder(temporary);
            try
            {
                var game = StorageGame();
                var statuses = new List<string>();
                byte[] expectedState;
                using (var capture = new HostRecordings(root, game, null, reportCapture: statuses.Add, segmentEntries: 2))
                {
                    OpenStorageGame(game);
                    Order(game, 0, Maneuver.Concede, 0);
                    expectedState = game.SaveState();
                    capture.Seal();
                }

                string file = Scenario.NativeCapture.PublishedHistories(root, "completed").Single();
                Require(Scenario.NativeCapture.IsChain(file) &&
                    statuses.SequenceEqual(new[] { DuelSession.CapturePending, DuelSession.CaptureSaved }) &&
                    !Directory.EnumerateFileSystemEntries(Path.Combine(root, "chains")).Any(),
                    "The rolled host capture did not publish and retire its spool");
                MatchChain.Result proof;
                using (var stream = MatchChain.OpenPrefix(file))
                    proof = Scenario.NativeCapture.VerifyPublishedChain(stream, interrupted: false);
                Require(proof.Complete && proof.Segments > 1 && proof.EndApplied == 3 && proof.EndTick == game.Tick &&
                    proof.Cursor.VerifiedGame.Winner == 1 &&
                    proof.Cursor.VerifiedGame.SaveState().AsSpan().SequenceEqual(expectedState),
                    "The published host chain changed the live command cut or authority");

                string Receipt(string status, byte[] seal) => FormattableString.Invariant(
                    $"{status} {game.Tick} 3 {proof.Segments} {RecordedMatch.Hex(seal)}");
                CheckVerifier(file, recover: false, 0, Receipt("COMPLETE", proof.Seal));

                var bytes = File.ReadAllBytes(file);
                string truncated = Path.Combine(root, "truncated.rcmc");
                HostRecordings.WriteNew(truncated, bytes[..^1]);
                CheckVerifier(truncated, recover: false, 3, "");
                CheckVerifier(truncated, recover: true, 4, Receipt("INCOMPLETE", proof.LastSegmentSeal));

                string corrupt = Path.Combine(root, "corrupt.rcmc");
                bytes[^1] ^= 1; // Keep the terminal frame present and break its seal.
                HostRecordings.WriteNew(corrupt, bytes);
                CheckVerifier(corrupt, recover: true, 3, "");
                Console.WriteLine($"PASS rolled host publication, {proof.Segments} verified segments, and native chain refusal and recovery");

                // The private owner must publish the whole continuation even
                // when the developer recording sink is disabled.
                string? prior = Environment.GetEnvironmentVariable("CROSSING_RECORD_DIR");
                try
                {
                    Environment.SetEnvironmentVariable("CROSSING_RECORD_DIR", null);
                    NetworkChecks.SavedChain(executable, new MatchLibrary(Path.Combine(root, "Chained saves")));
                }
                finally { Environment.SetEnvironmentVariable("CROSSING_RECORD_DIR", prior); }
            }
            catch
            {
                Scenario.AttachHostEvidence(root);
                Console.Error.WriteLine("Preserved failed host chain control in " + root);
                throw;
            }
            temporary.Delete(true);

            void CheckVerifier(string path, bool recover, int expectedExit, string expected)
            {
                var start = new ProcessStartInfo(executable)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    ArgumentList = { "--verify-chain", path }
                };
                if (recover) start.ArgumentList.Add("--recover");
                using var process = Process.Start(start) ?? throw new IOException("Missing native chain verifier.");
                try
                {
                    var output = process.StandardOutput.ReadToEndAsync();
                    var error = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(30_000)) throw new TimeoutException("Native chain verifier did not exit.");
                    string result = output.GetAwaiter().GetResult();
                    string details = error.GetAwaiter().GetResult();
                    Require(process.ExitCode == expectedExit &&
                        result == (expected.Length == 0 ? "" : expected + Environment.NewLine),
                        $"Native chain verdict {Path.GetFileName(path)}, recover={recover}: " +
                        $"{process.ExitCode}/{expectedExit}, output {result}. {details}");
                }
                finally { if (!process.HasExited) process.Kill(true); }
            }
        }
    }

    internal static class ScenarioHarnessChecks
    {
        private static void Require(bool passed, string message,
            [System.Runtime.CompilerServices.CallerArgumentExpression("passed")] string? predicate = null,
            [System.Runtime.CompilerServices.CallerFilePath] string file = "",
            [System.Runtime.CompilerServices.CallerMemberName] string member = "",
            [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        {
            Scenario.Situation.ObservePreparationAssertion(passed,predicate,message,file,member,line);
            if (!passed) throw Scenario.Assertion(message, predicate);
        }

        private static RecordedMatch ReadHistory(string file)
        {
            var history = RecordedMatch.Read(Read(file));
            history.Verify();
            return history;
        }

        private static Duel Ready(Duel game)
        {
            foreach (int seat in new[] { 0, 1 }) Scenario.Order(game, seat, new Directive(Maneuver.Commit, 1));
            return game;
        }

        private static string Failed(Action test, string root)
        {
            try { Scenario.Run("isolated", test, "Tools/scenario.sh suite NETWORK", root, silent:true); }
            catch (Exception e) when (e.Data["ScenarioFolder"] is string folder) { return folder; }
            throw new Exception("The negative control passed.");
        }

        private static void Histories(string root)
        {
            string completed = Path.Combine(root, "simulator", "completed");
            var manual = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, survey:RidgeMap.Generate(68231));
            Scenario.Run("manual", () =>
            {
                using (var capture = Scenario.Record(manual, 3, 2))
                    Scenario.Advance(Ready(manual), 6);
                manual.Step(); // the manually closed stream must not grow
            }, "manual", root, true);
            var original = ReadHistory(Directory.GetFiles(completed).Single());
            Require(original.EndTick == 6 && manual.Tick == 7 && original.Seed == 68231 &&
                original.SnapshotEvery == 3 && original.FingerprintEvery == 2 && !original.Staged, "Manual recording was not sealed.");

            // A clock jump starts a new staged stream. An imported survey
            // may carry an annotation only on the active recorder.
            const int seed = 5139;
            var clock = Path.Combine(root, "staged-clock");
            Scenario.Run("staged clock", () =>
            {
                var drawn = RidgeMap.Generate(seed);
                Require(RidgeMap.TryBlueprint(drawn.Blueprint(), out var chart) &&
                    chart.SameSurvey(drawn) && chart.SourceSeed == null, "Imported survey lost geometry or inferred a seed.");
                var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, survey:chart);
                using var capture = Scenario.Record(game, seed:seed);
                Require(game.SourceSeed == null && capture.SourceSeed == seed, "Recorder relabeled an imported survey.");
                Ready(game);
                using (new Scenario.Edit(game))
                {
                    void Reject(Action publish)
                    {
                        try { publish(); throw new Exception("Published an incomplete fixture."); }
                        catch (InvalidOperationException e) when (e.Message.Contains("incomplete fixture")) { }
                    }
                    Reject(() => capture.Capture());
                    Reject(() => capture.PublishTimeline());
                    game.StageOpponent();
                    game.Step();
                }
                var next = game.Recording!.Capture();
                Require(next.Staged && next.StagedAtStart && next.Seed == seed && next.StartTick == 1,
                    "Staged clock lost the recorder annotation.");
                next.Verify();
            }, "staged clock", clock, true);
            var branches = Directory.GetFiles(Path.Combine(clock, "simulator", "completed")).Select(ReadHistory).ToArray();
            Require(branches.Length == 2 && branches.All(h => h.Seed == seed) &&
                branches.Single(h => !h.Staged).EndTick == 0 && branches.Single(h => h.Staged).StartTick == 1,
                "Staged clock replaced the preceding live cut.");

            const string expected = "the missing deployment";
            string failed = Failed(() =>
            {
                var game = Ready(Scenario.Open(Arena.Ridge, Side.Custodians, Side.FarShore));
                Require(game.View(0).Layout.SameSurvey(RidgeMap.Reference) && game.Config.Equals(RidgeConfig.Standard) &&
                    game.Recording != null && !game.StagedSource, "Default setup lost live rules, geometry or recording.");
                var staged = original.Fork(3);
                staged.StageOpponent();
                Scenario.Staged(staged);
                var alternative = Scenario.Fork(original, 4);
                using (new Scenario.Edit(alternative)) alternative.StageOpponent();
                Scenario.Until(game, 5, () => game.Tick >= 6, expected);
            }, root);
            var history = ReadHistory(Path.Combine(failed, "history.rcm"));
            using var failure = JsonDocument.Parse(Read(Path.Combine(failed, "failure.json")));
            var row = failure.RootElement;
            Require(history.EndTick == 5 && !history.Staged && history.InputCount == 2 &&
                row.GetProperty("failingTick").GetInt32() == 5 && row.GetProperty("expected").GetString() == expected &&
                row.GetProperty("actual").GetString()!.Contains("Actual Ridge tick 5") &&
                ReadHistory(Path.Combine(failed, "checkpoint.rcm")).EndTick == 4 &&
                !File.Exists(Path.Combine(failed, "managed.json")), "Timeout, focus or untrusted reproduction text.");
            var fork = ReadHistory(Path.Combine(failed, "related-1", "history.rcm"));
            var staged = ReadHistory(Path.Combine(failed, "related-2", "history.rcm"));
            Require(fork.Staged && fork.StartTick == 4 && fork.Input(0).Origin == InputOrigin.Fixture &&
                staged.Staged && staged.StartTick == 3 && staged.InputCount == 0 && !original.Staged, "Branch provenance.");

            string divergence = Failed(() =>
            {
                var game = Ready(Scenario.Open(Arena.Ridge, Side.Custodians, Side.FarShore));
                Scenario.Advance(game, 3);
                game.StageOpponent(); // deliberately omit Scenario.Edit
                game.Step();
            }, root);
            Require(ReadHistory(Path.Combine(divergence, "history.rcm")).EndTick == 3 &&
                File.Exists(Path.Combine(divergence, "divergence.json")), "Last verified prefix lost.");
            try { ReadHistory(Path.Combine(divergence, "attempt.rcm")); throw new Exception("Unrecorded edit certified."); }
            catch (InvalidDataException) { }

            for (int i = 0; i < 4; i++)
                Scenario.Run("legal", () => Ready(Scenario.Open(Arena.Ridge, Side.Custodians, Side.FarShore)).Step(),
                    "legal", root, true);
            Require(Directory.GetFiles(completed).Length == 2 && Directory.GetDirectories(Path.Combine(root, "failed")).Length == 2 &&
                ReadHistory(Path.Combine(failed, "history.rcm")).FinalFingerprint == history.FinalFingerprint,
                "Completed retention deleted a failure.");
            string Broken(byte[] input, bool seek = false)
            {
                try
                {
                    var source = OpenArchive(input, !seek);
                    if (seek) RestoreArchive(input, source, () => source.Window(source.StartTick, source.EndTick));
                }
                catch (InvalidDataException error) when (error.Data["ScenarioFolder"] is string path)
                {
                    Require(File.Exists(Path.Combine(path, "failure.json")) &&
                        Read(Path.Combine(path, "original.rcm")).SequenceEqual(input), "Lost original archive.");
                    return path;
                }
                throw new Exception("Expected a damaged history.");
            }
            string damaged = Broken(new byte[] { 1 });
            Require(!File.Exists(Path.Combine(damaged, "checkpoint.rcm")), "Invented a damaged archive checkpoint.");
            var invalid = Read(Path.Combine(divergence, "attempt.rcm"));
            foreach (var drift in new[] { Broken(invalid), Broken(invalid, true) })
            {
                using var evidence = JsonDocument.Parse(Read(Path.Combine(drift, "failure.json")));
                Require(ReadHistory(Path.Combine(drift, "history.rcm")).EndTick == 3 &&
                    ReadHistory(Path.Combine(drift, "checkpoint.rcm")).EndTick <= 3 &&
                    evidence.RootElement.GetProperty("failingTick").GetInt32() == 4 &&
                    evidence.RootElement.GetProperty("operation").GetInt32() == 2 &&
                    File.Exists(Path.Combine(drift, "recent.json")), "Lost source divergence or last verified prefix.");
            }
            if (!OperatingSystem.IsWindows())
            {
                const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                Require((File.GetUnixFileMode(failed) & ~(owner | UnixFileMode.UserExecute)) == 0, "Public folder.");
                foreach (string file in Directory.GetFiles(failed))
                    Require((File.GetUnixFileMode(file) & ~owner) == 0, "Public evidence.");
            }
            string ambiguous = Failed(() =>
            {
                var primary = Ready(Scenario.Open(Arena.Ridge, Side.Custodians, Side.FarShore));
                Scenario.Advance(primary, 3);
                Scenario.Advance(Ready(Scenario.Open(Arena.Ridge, Side.Custodians, Side.FarShore)), 7);
                Require(primary.Tick == 4, "Primary clock");
            }, root);
            foreach (string dir in new[] { ambiguous, Path.Combine(ambiguous, "related-1") })
            {
                using var report = JsonDocument.Parse(Read(Path.Combine(dir, "failure.json")));
                var item = report.RootElement;
                Require(item.GetProperty("failingTick").ValueKind == JsonValueKind.Null && item.GetProperty("related").GetBoolean() &&
                    item.GetProperty("expected").GetString() == "primary.Tick == 4" && !item.GetProperty("actual").GetBoolean() &&
                    item.GetProperty("message").GetString() == "Primary clock", "Attributed an unfocused failure to a sibling.");
            }
            HostIsolation(original);
        }

        private static void HostIsolation(RecordedMatch source)
        {
            string root = Home;
            string unrelated = HostRecordings.Store(root, source, true);
            using (var capture = new Scenario.NativeCapture())
            {
                for (int i = 0; i < 3; i++)
                {
                    var host = new ProcessStartInfo();
                    capture.Route(host, _ => { });
                    HostRecordings.Store(host.Environment[DuelSession.DeveloperRecordingDirectory]!, source, false);
                }
                var interrupted = new ProcessStartInfo();
                capture.Route(interrupted, _ => { });
                var partial = HostRecordings.Store(interrupted.Environment[DuelSession.DeveloperRecordingDirectory]!, source, true);
                Save(Path.ChangeExtension(partial, ".txt"), new byte[] { 1 });
                Require(Home != root && capture.Histories().Length == 4 && !capture.Histories().Contains(unrelated),
                    "Grouped native recording leaked across runs or rotated prematurely.");
            }
            Require(Home == root && HostRecordings.Keep == 2 && Directory.GetFiles(Path.Combine(root, "completed")).Length == 2 &&
                File.Exists(unrelated) && Directory.GetFiles(Path.Combine(root, "failed"), "*.txt").Length == 1,
                "Native recording controls, failures or interruption note lost.");
        }

        internal static void RequiredControlRetention()
        {
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, survey: RidgeMap.Generate(68231));
            using var history = Scenario.Record(game, 3, 2);
            Scenario.Advance(Ready(game), 6);
            var source = history.Capture();
            source.Verify();
            Scenario.Isolated(() => RequiredRecordings(source));
        }

        private static void RequiredRecordings(RecordedMatch source)
        {
            string root = DirectoryFor(Path.Combine(Home, "owned-controls"));
            string simulator = Path.Combine(root, "simulator");
            const string recordRoot = DuelSession.DeveloperRecordingDirectory, keep = "CROSSING_RECORD_KEEP";
            string? previousRoot = Environment.GetEnvironmentVariable(recordRoot);
            string? previousKeep = Environment.GetEnvironmentVariable(keep);
            string? previousCase = Environment.GetEnvironmentVariable(Scenario.CaseRecordingDirectory);
            try
            {
                Environment.SetEnvironmentVariable(recordRoot, root);
                Environment.SetEnvironmentVariable(Scenario.CaseRecordingDirectory, root);
                Environment.SetEnvironmentVariable(keep, null);
                Require(HostRecordings.Keep == 16 && Scenario.OwnsRecordingRoot(root) &&
                    !Scenario.OwnsRecordingRoot(simulator), "Wrong case authority or ordinary retention default.");
                var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore,
                    survey: RidgeMap.Generate(68231));
                Scenario.Run("required recorder", () =>
                {
                    for (int i = 0; i < 17; i++)
                    {
                        using var capture = Scenario.Record(game);
                        if (i == 0) Ready(game);
                        Scenario.Advance(game, 1);
                    }
                }, "required recorder", root, silent:true);
                string[] initial = Directory.GetFiles(Path.Combine(simulator, "completed"), "*.rcm");
                Require(initial.Length == 17 && initial.Select(f => ReadHistory(f).EndTick)
                    .OrderBy(t => t).SequenceEqual(Enumerable.Range(1, 17)), "Case lost a recorder through the ordinary default.");

                Environment.SetEnvironmentVariable(keep, "1000");
                Require(HostRecordings.Keep == 1000, "The upper routine retention control was not active.");
                string last = initial[0];
                for (int i = initial.Length; i < 1001; i++)
                    last = HostRecordings.StoreRequired(simulator, source);
                Require(Directory.GetFiles(Path.Combine(simulator, "completed"), "*.rcm").Length == 1001 &&
                    initial.All(File.Exists) && ReadHistory(last).FinalFingerprint == source.FinalFingerprint,
                    "A required control aged out of its live worker case.");

                Environment.SetEnvironmentVariable(keep, null);
                string routine = Path.Combine(root, "routine");
                Environment.SetEnvironmentVariable(Scenario.CaseRecordingDirectory, routine);
                for (int i = 0; i < 17; i++) HostRecordings.Store(routine, source, false);
                Require(Directory.GetFiles(Path.Combine(routine, "completed"), "*.rcm").Length == 16,
                    "A case marker changed ordinary host rotation.");
                Environment.SetEnvironmentVariable(Scenario.CaseRecordingDirectory, root);

                string native;
                var originalOutput = Console.Out;
                using var declarations = new StringWriter();
                try
                {
                    Console.SetOut(declarations);
                    using var capture = new Scenario.NativeCapture();
                    var launch = new ProcessStartInfo();
                    Action<string> status = capture.Route(launch, _ => { });
                    native = HostRecordings.Store(launch.Environment[recordRoot]!, source, false);
                    status(DuelSession.CaptureSaved);
                    capture.PublishEvidence();
                    Require(declarations.ToString().Contains("HOST_EVIDENCE hosts-", StringComparison.Ordinal),
                        "The worker omitted its native recording declaration.");
                    File.Delete(native);
                    bool rejected = false;
                    try { capture.PublishEvidence(); }
                    catch (InvalidDataException) { rejected = true; }
                    Require(rejected, "Missing acknowledged native recording was accepted.");
                    native = HostRecordings.Store(launch.Environment[recordRoot]!, source, false);
                }
                finally { Console.SetOut(originalOutput); }
                Require(File.Exists(native) && ReadHistory(native).FinalFingerprint == source.FinalFingerprint,
                    "Native disposal rotated a required recording.");
                ChainedNativeRecording(interrupted:false);
                ChainedNativeRecording(interrupted:true);
            }
            finally
            {
                Environment.SetEnvironmentVariable(recordRoot, previousRoot);
                Environment.SetEnvironmentVariable(keep, previousKeep);
                Environment.SetEnvironmentVariable(Scenario.CaseRecordingDirectory, previousCase);
            }
            Console.WriteLine("PASS case-owned 17 and 1001 required controls, ordinary rotation and missing acknowledged native evidence");
        }

        private static void Regress(string root,Action<string,object> observe)
        {
            // Block only successful retention, leaving failure evidence writable.
            // Use an actual unsplit suite to verify a multi-history retry.
            // The research controls are separate jobs and are checked below.
            const string suite = "RULE_SITING";
            const int histories = 3;
            Require(!Checks.Resolve(suite).LocalFamilies, "Whole retry lost its grouped owner.");
            Environment.SetEnvironmentVariable("CROSSING_RECORD_KEEP", histories.ToString(System.Globalization.CultureInfo.InvariantCulture));
            string blocked = DirectoryFor(Path.Combine(root, "blocked"));
            Save(Path.Combine(blocked, "simulator"), Array.Empty<byte>());
            Environment.SetEnvironmentVariable("CROSSING_RECORD_DIR", blocked);
            string bundle;
            var stderr = Console.Error;
            using var errors = new StringWriter();
            try
            {
                Console.SetError(errors);
                Environment.SetEnvironmentVariable("CROSSING_RIDGE_FOCUS", "1");
                try { Checks.Suite(suite); throw new Exception("Expected blocked recording."); }
                catch (IOException e) when (e.Data["ScenarioFolder"] is string folder)
                { bundle = folder; }
            }
            finally { Console.SetError(stderr); }
            string original = Path.Combine(bundle, "case.json");
            string hash = Hash(Read(original));
            using var doc = JsonDocument.Parse(Read(original));
            Require(Environment.GetEnvironmentVariable("CROSSING_RIDGE_FOCUS") == "1" &&
                !doc.RootElement.GetProperty("controls").GetProperty("flags").EnumerateArray()
                    .Any(f => f.GetString() == "CROSSING_RIDGE_FOCUS"), "Inherited a stale suite selector or lost the caller's flag.");
            Require(doc.RootElement.GetProperty("suite").GetString() == suite &&
                doc.RootElement.GetProperty("name").GetString() == suite &&
                doc.RootElement.GetProperty("matches").GetInt32() == histories &&
                doc.RootElement.GetProperty("controls").GetProperty("flags").EnumerateArray().Select(flag => flag.GetString())
                    .Take(2).SequenceEqual(new[] { "CROSSING_FULL_RIDGE", "CROSSING_COAST_SWEEP" }), "Lost suite or launch flags.");
            Environment.SetEnvironmentVariable("CROSSING_RECORD_SNAPSHOT", "7");
            Environment.SetEnvironmentVariable("CROSSING_COAST_SWEEP", null);
            Environment.SetEnvironmentVariable("CROSSING_FULL_RIDGE", null);
            int Run(string input, string destination) =>
                ScenarioCommand.Run(new[] { "regress", input, "--output", destination });
            Require(Run(bundle, root) == 0, "The original assertion group did not rerun.");
            string results = Path.Combine(root, "regressions");
            string result = Directory.GetDirectories(results).Single();
            Require(File.Exists(Path.Combine(result, "rerun.json")) && !File.Exists(Path.Combine(result, "baseline.json")) &&
                Directory.GetFiles(Path.Combine(result, "simulator", "completed")).Select(p => ReadHistory(p).SnapshotEvery)
                    .SequenceEqual(Enumerable.Repeat(2, histories)) &&
                Hash(Read(original)) == hash && Home == blocked && HostRecordings.SnapshotEvery == 7 &&
                Environment.GetEnvironmentVariable("CROSSING_FULL_RIDGE") == null, "Changed controls, original or baseline.");

            string copy = DirectoryFor(Path.Combine(root, "tamper"));
            foreach (string dir in Directory.GetDirectories(bundle, "*", SearchOption.AllDirectories))
                DirectoryFor(Path.Combine(copy, Path.GetRelativePath(bundle, dir)));
            foreach (string file in Directory.GetFiles(bundle, "*", SearchOption.AllDirectories))
                Save(Path.Combine(copy, Path.GetRelativePath(bundle, file)), Read(file));
            void Reject(string file, byte[] changed)
            {
                string path = Path.Combine(copy, file);
                byte[] before = Read(path);
                File.WriteAllBytes(path, changed);
                Require(Run(copy, root) == 2 && Directory.GetDirectories(results).Length == 1, "Accepted edited " + file);
                File.WriteAllBytes(path, before);
            }
            try
            {
                Console.SetError(errors);
                Reject("case.json", System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(original).Replace(suite, "NETWORK")));
                Reject("case.json", System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(original).Replace(suite, suite + ";false")));
                Reject("case.json", System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(original).Replace(suite, "TACTICS")));
                Reject("failure.json", new byte[] { 123, 125 });
                for (int i = 1; i < histories; i++)
                    Reject(Path.Combine("related-" + i, "history.rcm"), Read(Path.Combine(copy, "history.rcm")));
                Require(Run(bundle, bundle) == 2 && !Directory.Exists(Path.Combine(bundle, "regressions")), "Wrote into original bundle.");
                if (!OperatingSystem.IsWindows())
                {
                    string alias = Path.Combine(root, "alias");
                    Directory.CreateSymbolicLink(alias, bundle);
                    Require(Run(bundle, Path.Combine(alias, "output")) == 2 && !Directory.Exists(Path.Combine(bundle, "output")),
                        "Linked output changed original evidence.");
                    Directory.Delete(alias);
                    string failure = Path.Combine(copy, "failure.json");
                    File.Delete(failure);
                    File.CreateSymbolicLink(failure, Path.Combine(bundle, "failure.json"));
                    Require(Run(copy, root) == 2 && Directory.GetDirectories(results).Length == 1, "Followed a linked file.");
                }
            }
            finally { Console.SetError(stderr); }
            observe("whole-group-retention-retry",
                new { Suite=suite, Histories=Directory.GetFiles(Path.Combine(result,"simulator","completed")).Length,
                    OriginalsIntact=Hash(Read(original))==hash, Outputs=Directory.GetDirectories(results).Length });
        }

        // Retention failure after the assertions must rerun this one real
        // action (including its recording), without restarting its siblings.
        private static void RegressOneCase(string root,Action<string,object> observe)
        {
            const string key = "ACTION_QUERY", id = "ServiceFieldAction";
            string blocked = DirectoryFor(Path.Combine(root, "blocked"));
            Save(Path.Combine(blocked, "simulator"), Array.Empty<byte>());
            Environment.SetEnvironmentVariable("CROSSING_RECORD_DIR", blocked);
            string bundle;
            var stderr = Console.Error;
            using var errors = new StringWriter();
            try
            {
                Console.SetError(errors);
                foreach (string invalid in new[] { "Unknown", "ACTION_QUERY." + id })
                {
                    try { Checks.RepeatCase(key, invalid); throw new Exception("Accepted an absent case."); }
                    catch (InvalidDataException) { }
                }
                try { Checks.RepeatCase("RULE_PREREQUISITES", id); throw new Exception("Accepted another owner."); }
                catch (InvalidDataException) { }
                try { Checks.RepeatCase(key, id); throw new Exception("Expected a blocked recorder."); }
                catch (IOException error) when (error.Data["ScenarioFolder"] is string folder) { bundle = folder; }
            }
            finally { Console.SetError(stderr); }
            string original = Path.Combine(bundle, "case.json");
            byte[] source = Read(original);
            using var receipt = JsonDocument.Parse(source);
            var data = receipt.RootElement;
            Require(data.GetProperty("suite").GetString() == key && data.GetProperty("family").GetString() == id &&
                data.GetProperty("matches").GetInt32() == 1, "Wrong failure case or recording group.");
            string destination = DirectoryFor(Path.Combine(root, "result"));
            Require(ScenarioCommand.Run(new[] { "regress", bundle, "--output", destination }) == 0,
                "The individual case failed on a writable destination.");
            var folderName = Directory.GetDirectories(Path.Combine(destination, "regressions")).Single();
            using var result = JsonDocument.Parse(Read(Path.Combine(folderName, "rerun.json")));
            Require(result.RootElement.GetProperty("family").GetString() == id &&
                result.RootElement.GetProperty("assertions").GetString() == "passed" &&
                Directory.GetFiles(Path.Combine(folderName, "simulator", "completed")).Length == 1 &&
                Read(original).SequenceEqual(source) && Home == blocked, "Reran siblings or changed the original case.");
            observe("single-case-retention-retry",
                new { Family=result.RootElement.GetProperty("family").GetString(),
                    Histories=Directory.GetFiles(Path.Combine(folderName,"simulator","completed")).Length,
                    OriginalsIntact=Read(original).SequenceEqual(source) });
        }

        internal static void Run()
        {
            // This probe itself must participate in the focused suite. The
            // nested failures below are controls with separate destinations.
            using var source = Scenario.Record(new Duel(Arena.Ridge, Side.Custodians, Side.FarShore));
            var cadence = source.Capture();
            Require(cadence.SnapshotEvery == HostRecordings.SnapshotEvery &&
                cadence.FingerprintEvery == HostRecordings.FingerprintEvery, "Ignored configured recorder intervals.");
            Require(source.OnClose != null && !ScenarioCommand.Native("SCENARIOS") &&
                !ScenarioCommand.Native("SCENARIO_LIMITS") && ScenarioCommand.Native("RECORDED_PAIR") &&
                ScenarioCommand.Native("SAVE_HOST") && ScenarioCommand.Native("CHAIN_HOST"), "Focused recording or native gate bypassed.");
            Scenario.ObserveOutcome("harness-admission",
                new { SnapshotEvery=cadence.SnapshotEvery, FingerprintEvery=cadence.FingerprintEvery,
                    Attached=source.OnClose!=null, Managed=ScenarioCommand.Native("SCENARIOS"),
                    Host=ScenarioCommand.Native("RECORDED_PAIR") }, "SCENARIOS.ScenarioHarnessChecks.Run");
            Scenario.Isolated(Exercise);
        }

        // The origin is independent of state equality. Replaying the same
        // bytes must never turn a staged test into an ordinary private save.
        private static void CheckpointOrigin()
        {
            const int seed=68231;
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,survey:RidgeMap.Generate(seed));
            var live=game.CaptureCheckpoint();
            Duel.RecordingCheckpoint staged;
            using (new Scenario.Edit(game))
            {
                staged=game.CaptureCheckpoint(); // Capture before the scope closes.
                using var attached=Scenario.Record(game);
                Require(attached.Capture().StagedAtStart,"Attachment inside an edit was labeled live");
            }
            Require(live.State.SequenceEqual(staged.State),"Recording origin changed the game fingerprint");
            foreach (var fixture in new[]{false,true})
            {
                var fork=(fixture ? staged : live).Restore();
                using var recording=Scenario.Record(fork);
                var history=recording.Capture();
                Require(history.Staged==fixture && history.StagedAtStart==fixture && history.Seed==seed &&
                    history.Fork(history.StartTick).StagedSource==fixture,"Checkpoint lost its recording origin");
                var bytes=history.Encode();
                if (!fixture) Require(!RecordedMatch.Decode(bytes).Staged,"Live checkpoint became a fixture");
                else
                {
                    try { RecordedMatch.Decode(bytes); throw new Exception("A staged checkpoint entered the player"); }
                    catch (InvalidDataException) { }
                }
            }
            var raw=Duel.RestoreState(game.SaveState(),game.Scale);
            void RejectRaw()
            {
                try { using var invalid=raw.Record(watch:true); throw new Exception("Re-recorded a bare state"); }
                catch (InvalidOperationException e) when (e.Message.Contains("raw checkpoint")) { }
                Require(raw.Recording==null && !raw.CanWatch,"Rejected origin changed the match");
            }
            RejectRaw();
            using (new Scenario.Edit(raw)) { }
            RejectRaw();
        }

        internal sealed record PreparationFrameworkOutputs(int Hq,int Crew);

        // This is a synthetic infrastructure control, not a migrated game
        // predicate. Its one saved preparation exercises the ordinary path.
        internal static void PreparationFramework()
        {
            const string recipe="framework-preparation-control";
            // One original game, one restored suffix and the same traced recipe.
            // Reject marker captures and unrelated auxiliary games before replay.
            var single = new[] { recipe };
            Require(Scenario.Situation.AdmitRetiredMembers(single, single, 1, 1),
                "A direct one-to-one timeline was not recognized.");
            static void Rejected(Action admit, string reason)
            {
                try { admit(); }
                catch (InvalidDataException error) when (error.Message.Contains(reason, StringComparison.Ordinal)) { return; }
                throw new InvalidOperationException($"Relocation admitted a mismatched recipe or recording count: {reason}.");
            }
            static void Refuse(string[] ids, string[] registered, int original, int restored, string reason) =>
                Rejected(() => Scenario.Situation.AdmitRetiredMembers(ids, registered, original, restored), reason);
            Refuse(single, single, 2, 1, "history count");
            Refuse(single, single, 1, 2, "history count");
            Refuse(new[] { recipe, recipe }, single, 1, 1, "distinct");
            Refuse(new[] { "framework-before-admission" }, new[] { "framework-before-admission" }, 1, 1, "Unsupported retired recipe");

            // A complete direct aggregate keeps its unconverted siblings in both
            // runs. Equal extra histories never admit a singleton.
            const string second="ridge-production";
            var pair = new[] { recipe, second };
            Require(Scenario.Situation.AdmitRetiredMembers(pair, pair, 2, 2) &&
                Scenario.Situation.AdmitRetiredMembers(new[] { second, recipe }, pair, 6, 6),
                "A complete direct aggregate was not recognized.");
            Refuse(single, single, 6, 6, "history count");
            Refuse(single, pair, 1, 1, "Partial or unregistered");
            Refuse(single, pair, 6, 6, "Partial or unregistered");
            Refuse(pair, single, 2, 2, "Partial or unregistered");
            Refuse(pair, new[] { recipe, "another-member" }, 2, 2, "Partial or unregistered");
            Refuse(pair, new[] { recipe, second, second }, 2, 2, "Partial or unregistered");
            Refuse(new[] { recipe, recipe }, pair, 2, 2, "distinct");
            Refuse(Array.Empty<string>(), pair, 2, 2, "distinct");
            Refuse(pair, pair, 1, 1, "history count");
            Refuse(pair, pair, 6, 5, "history count");
            Refuse(pair, pair, 5, 6, "history count");

            // Every extra history in an admitted equal-count group owes proof.
            Require(Scenario.Situation.AdmitRetiredRecordings(single, single, 1, 1) == (true, 0) &&
                Scenario.Situation.AdmitRetiredRecordings(single, single, 6, 6) == (true, 5) &&
                Scenario.Situation.AdmitRetiredRecordings(pair, pair, 6, 6) == (true, 4),
                "Retired recordings lost their owed sibling proof.");
            foreach (var (ids, registered, before, after, reason) in new[] {
                (single, single, 6, 5, "history count"), (single, single, 5, 6, "history count"),
                (single, single, 0, 0, "history count"), (pair, pair, 6, 5, "history count"),
                (single, pair, 6, 6, "Partial or unregistered"),
                (new[] { "framework-before-admission" }, new[] { "framework-before-admission" }, 6, 6, "Unsupported retired recipe") })
                Rejected(() => Scenario.Situation.AdmitRetiredRecordings(ids, registered, before, after), reason);
            foreach (string other in new[] { "framework-before-admission", "shared-route-berth-orders" })
                Refuse(new[] { recipe, other }, new[] { recipe, other }, 2, 2, "Unsupported retired recipe");
            Refuse(new[] { recipe, "unknown-member" }, new[] { recipe, "unknown-member" }, 2, 2, "Unknown saved situation");

            // An inherited singleton may retire auxiliary histories. An
            // inherited aggregate owes every sibling in both runs.
            Require(!Scenario.Situation.AdmitRetiredHistories(0, 1, 2, 1) &&
                !Scenario.Situation.AdmitRetiredHistories(0, 2, 2, 2) &&
                !Scenario.Situation.AdmitRetiredHistories(0, 2, 6, 6), "An inherited capture was not recognized.");
            foreach (var (direct, inherited, before, after, reason) in new[] {
                (0, 1, 1, 1, "history count"), (0, 1, 2, 2, "history count"), (0, 2, 4, 2, "history count"),
                (0, 2, 2, 4, "history count"), (0, 2, 1, 1, "history count"),
                (1, 1, 2, 2, "Unsupported retired group"), (2, 1, 6, 6, "Unsupported retired group"),
                (0, 0, 1, 1, "Unsupported retired group") })
                Rejected(() => Scenario.Situation.AdmitRetiredHistories(direct, inherited, before, after), reason);
            // This case owns the saved member used by the sibling controls.
            WithPrivateEnvironment(OriginalSiblingDraws);
            var (d,values)=Scenario.Situation.LoadTimeline<PreparationFrameworkOutputs>(recipe);
            using var assertions=Scenario.Situation.PreparationAssertions(recipe);
            var recording=d.Recording ?? throw new InvalidDataException("Missing framework control recorder.");
            var original=recording.Capture();
            if (Scenario.Situation.WantsPreparationMarker("framework-before-admission"))
                Scenario.Situation.MarkPreparation("framework-before-admission",d,values);
            Require(original.Staged && !original.StagedAtStart && d.AllActiveSeatsReady,
                "Framework preparation lost original deployment or staged edit.");
            Scenario.Order(d,0,new Directive(Maneuver.Shelter,values.Crew,values.Hq));
            for (int step=0;step<2;++step)
            {
                if (Scenario.Situation.WantsPreparationMarker("framework-admission-step"))
                    Scenario.Situation.MarkPreparation("framework-admission-step",d,values);
                d.Step();
            }
            // The same bounded physical admission used by the game checks.
            for (int tick=0;tick<Duel.Rate*4 && d.View(0).Residents.Length==0;++tick) d.Step();
            Require(d.View(0).Residents.Any(row => row.Id==values.Crew && row.Host==values.Hq),
                "Framework saved preparation did not admit the actual crew.");
            if (Scenario.Situation.WantsPreparationMarker("framework-after-admission"))
                Scenario.Situation.MarkPreparation("framework-after-admission",d,values);

            var full=recording.Capture();
            var cursor=full.Timeline.Open(full.Timeline.At(full.StartTick,0));
            cursor.Advance(original.EndTick,original.InputCount);
            var prefix=full.PreparedPrefix(cursor);
            Require(prefix.Staged && !prefix.StagedAtStart && prefix.Encode().SequenceEqual(original.Encode()),
                "Preparation prefix changed initial authority or exact original journal.");
            bool rejected=false;
            try { _=full.PreparedPrefix(original.Timeline.Open(original.Timeline.End)); }
            catch (ArgumentException) { rejected=true; }
            Require(rejected,"Preparation prefix accepted a foreign cursor.");
        }

        // Running a split suite directly still reports both failures. Each
        // retry must replay just its own history and original assertions.
        private static void RegressPrerequisites(string root,Action<string,object> observe)
        {
            const string suite = "RULE_PREREQUISITES";
            string blocked = DirectoryFor(Path.Combine(root, "blocked"));
            Save(Path.Combine(blocked, "simulator"), Array.Empty<byte>());
            Environment.SetEnvironmentVariable("CROSSING_RECORD_DIR", blocked);
            var expected = new HashSet<string>(StringComparer.Ordinal) { "StudyQuote", "AssemblyBay" };
            var recovered=new List<string>();
            try { Checks.Suite(suite); throw new Exception("Expected both retentions to fail."); }
            catch (AggregateException group)
            {
                Require(group.InnerExceptions.Count == expected.Count, "A failed prerequisite did not report once.");
                foreach (var error in group.InnerExceptions)
                {
                    if (error is not IOException || error.Data["ScenarioFolder"] is not string folder) throw;
                    var input = Path.Combine(folder, "case.json");
                    var before = Read(input);
                    using var details = JsonDocument.Parse(before);
                    var info = details.RootElement;
                    string name = info.GetProperty("family").GetString()!;
                    Require(expected.Remove(name) && info.GetProperty("suite").GetString() == suite &&
                        info.GetProperty("matches").GetInt32() == 1, "Invalid prerequisite history or duplicate owner.");
                    string destination = DirectoryFor(Path.Combine(root, name));
                    Require(ScenarioCommand.Run(new[] { "regress", folder, "--output", destination }) == 0,
                        "The original prerequisite did not rerun.");
                    var rerun = Directory.GetDirectories(Path.Combine(destination, "regressions")).Single();
                    using var result = JsonDocument.Parse(Read(Path.Combine(rerun, "rerun.json")));
                    Require(result.RootElement.GetProperty("family").GetString() == name &&
                        result.RootElement.GetProperty("assertions").GetString() == "passed" &&
                        Directory.GetFiles(Path.Combine(rerun, "simulator", "completed")).Length == 1 &&
                        Read(input).AsSpan().SequenceEqual(before), "A sibling ran or the original prerequisite changed.");
                    recovered.Add(name);
                }
            }
            Require(expected.Count == 0, "Incomplete prerequisite retries.");
            observe("prerequisite-retention-retries",
                new { Cases=recovered.OrderBy(name=>name,StringComparer.Ordinal).ToArray(), Remaining=expected.Count });
        }

        // Real recordings, in different orders and beside an unrelated sibling
        // that shares an opening but not the member's exact operations.
        private static void CapturedMemberClaims()
        {
            var survey=RidgeMap.Generate(68231);
            (RecordedMatch Cut,RecordedMatch Full) Play(Side home,Side away,int firstSeat)
            {
                var game=new Duel(Arena.Ridge,home,away,survey:survey);
                using var recording=Scenario.Record(game);
                foreach (int seat in new[]{firstSeat,1-firstSeat})
                    Require(game.Apply(seat,new Directive(Maneuver.Commit,1)),"Member control admission");
                var cut=recording.Capture();
                for (int step=0;step<3;++step) game.Step();
                return (cut,recording.Capture());
            }
            var first=Play(Side.Custodians,Side.FarShore,0);
            var second=Play(Side.FarShore,Side.Custodians,0);
            var sibling=Play(Side.Custodians,Side.FarShore,1).Full;
            static RecordedMatch Copy(RecordedMatch history) => RecordedMatch.Decode(history.Encode());
            var original=new[]{first.Full,sibling,second.Full};
            var restored=new[]{Copy(sibling),Copy(second.Full),Copy(first.Full)};
            var siblingClaims=new HashSet<RecordedMatch>();
            var restoredClaims=new HashSet<RecordedMatch>();
            var fresh=new HashSet<RecordedMatch>{first.Full,second.Full};
            void ClaimSibling(RecordedMatch cut) =>
                Scenario.Situation.ClaimRestoredSibling("retained",cut,original,restored,siblingClaims,restoredClaims,fresh);
            ClaimSibling(sibling);
            Require(siblingClaims.SetEquals(new[]{sibling}) && restoredClaims.SetEquals(new[]{restored[0]}),
                "Unchanged restored sibling did not bind its exact run.");
            foreach (var cut in new[]{sibling,first.Cut})
            {
                try { ClaimSibling(cut); }
                catch (InvalidDataException) { continue; }
                throw new InvalidOperationException("Reused or fresh original counted as a retained sibling.");
            }
            var usedOld=new HashSet<RecordedMatch>();
            var usedNew=new HashSet<RecordedMatch>();
            var a=Scenario.Situation.ClaimMember("first",first.Cut,original,restored,usedOld,usedNew);
            var b=Scenario.Situation.ClaimMember("second",second.Cut,original,restored,usedOld,usedNew);
            Require(a.Original==original[0] && a.Restored==restored[2] && b.Original==original[2] && b.Restored==restored[1] &&
                usedOld.Count==2 && usedNew.Count==2,"A member claimed another recording");

            void Refuse(RecordedMatch[] before,RecordedMatch[] after,HashSet<RecordedMatch>? claimedOld=null,
                HashSet<RecordedMatch>? claimedNew=null)
            {
                try { Scenario.Situation.ClaimMember("first",first.Cut,before,after,claimedOld ?? new(),claimedNew ?? new()); }
                catch (InvalidDataException) { return; }
                throw new InvalidOperationException("Claimed a missing, ambiguous or reused member recording.");
            }
            Refuse(new[]{sibling,second.Full},restored);
            Refuse(original,new[]{restored[0],restored[1]});
            Refuse(new[]{first.Full,Copy(first.Full),second.Full},restored);
            Refuse(original,new[]{restored[2],Copy(first.Full),restored[1]});
            Refuse(original,restored,claimedOld:usedOld);
            Refuse(original,restored,claimedNew:usedNew);

            // After one claim, account for every other history by content.
            int Siblings(RecordedMatch[] before,RecordedMatch[] after)
            {
                var claimedOld=new HashSet<RecordedMatch>();
                var claimedNew=new HashSet<RecordedMatch>();
                Scenario.Situation.ClaimMember("first",first.Cut,before,after,claimedOld,claimedNew);
                return Scenario.Situation.VerifySiblings("first",before,after,claimedOld,claimedNew);
            }
            void RefuseSiblings(RecordedMatch[] before,RecordedMatch[] after,string reason)
            {
                try { Siblings(before,after); }
                catch (InvalidDataException error) when (error.Message.Contains(reason,StringComparison.Ordinal)) { return; }
                throw new InvalidOperationException($"Admitted unproved sibling histories: {reason}.");
            }
            Require(Siblings(original,restored)==2 && Siblings(new[]{first.Full},new[]{Copy(first.Full)})==0,
                "Equal sibling histories were not matched.");
            var twice=new[]{first.Full,sibling,Copy(sibling),second.Full};
            Require(Siblings(twice,new[]{Copy(second.Full),Copy(sibling),Copy(first.Full),Copy(sibling)})==3,
                "Equal repeated siblings were not matched.");

            const string unmatched="Unmatched sibling histories";
            var changed=Play(Side.FarShore,Side.Custodians,1).Full;
            // Each new game draws its own private deposits, even on one survey.
            var redrawn=Play(Side.FarShore,Side.Custodians,0).Full;
            // Two selected members in a six-history group leave four siblings.
            // Match their full identities and multiplicities after both claims.
            var group=new[]{first.Full,second.Full,sibling,Copy(sibling),changed,Copy(changed)};
            int AggregateSiblings(RecordedMatch[] after)
            {
                var claimedOld=new HashSet<RecordedMatch>();
                var claimedNew=new HashSet<RecordedMatch>();
                Scenario.Situation.ClaimMember("first",first.Cut,group,after,claimedOld,claimedNew);
                Scenario.Situation.ClaimMember("second",second.Cut,group,after,claimedOld,claimedNew);
                return Scenario.Situation.VerifySiblings("aggregate",group,after,claimedOld,claimedNew);
            }
            Require(AggregateSiblings(group.Reverse().Select(Copy).ToArray())==4,"Aggregate left sibling histories unproved.");
            var replaced=group.Select(Copy).ToArray();
            replaced[^1]=Copy(sibling);
            try
            {
                AggregateSiblings(replaced);
                throw new InvalidOperationException("Aggregate admitted a replaced sibling at the same total history count.");
            }
            catch (InvalidDataException error) when (error.Message.Contains(unmatched,StringComparison.Ordinal)) { }
            replaced[^1]=Copy(second.Full);
            try
            {
                AggregateSiblings(replaced);
                throw new InvalidOperationException("Aggregate admitted two witnesses of one selected member.");
            }
            catch (InvalidDataException error) when (error.Message.Contains("ambiguous",StringComparison.Ordinal)) { }
            foreach (var after in new[] {
                new[]{Copy(first.Full),Copy(sibling)}, // Missing.
                new[]{Copy(first.Full),Copy(sibling),Copy(changed)}, // Different operations.
                new[]{Copy(first.Full),Copy(sibling),Copy(redrawn)}, // Same operations, different draw.
                new[]{Copy(first.Full),Copy(sibling),Copy(second.Cut)}, // Shortened.
                new[]{Copy(first.Full),Copy(sibling),Copy(sibling)}, // Duplicated in place of another.
                new[]{Copy(first.Full),Copy(sibling),Copy(second.Full),Copy(second.Full)} }) // Extra.
            {
                RefuseSiblings(original,after,unmatched);
                RefuseSiblings(after,original,unmatched);
            }
            // The same identities and total can still hide a changed multiplicity.
            RefuseSiblings(twice,new[]{Copy(first.Full),Copy(sibling),Copy(second.Full),Copy(second.Full)},unmatched);
            // A second witness of the cut is ambiguous even when both runs agree.
            var ambiguous=new[]{first.Full,Copy(first.Full),sibling};
            RefuseSiblings(ambiguous,ambiguous.Select(Copy).ToArray(),"ambiguous");

            // Equal content is not enough. The shared sibling must also replay.
            var marks=second.Full.Marks.ToArray();
            var end=marks[^1];
            marks[^1]=new MatchMark(end.Tick,end.Applied,new byte[RecordedMatch.HashLength],null);
            var broken=new RecordedMatch(second.Full.Inputs,marks,second.Full.SnapshotEvery,second.Full.FingerprintEvery,
                second.Full.Seed,second.Full.StagedAtStart,second.Full.Scale);
            RefuseSiblings(new[]{first.Full,broken},new[]{Copy(first.Full),broken},"Replay diverged");
        }

        // FieldReports opens its second world on public survey 68231. Its
        // private deposits must come from that exact original recording.
        // Each game opens through Scenario.Open inside its own case scope.
        private static void OriginalSiblingDraws(string root)
        {
            const string recipe="framework-preparation-control";
            static int Field(string key) => Enumerable.Range(0,RidgeConfig.Count)
                .Single(i => RidgeConfig.Setting(i).Key==key);
            int[] values=RidgeConfig.Standard.ToArray();
            values[Field("worksEnabled")]=0;
            values[Field("fog")]=0;
            Require(RidgeConfig.TryCreate(values,out var rules),"Invalid sibling control rules");
            static RidgeMap Survey()=>RidgeMap.Generate(68231,false);
            Duel Battle(RidgeMap? ground)=>Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,rules,false,ground);
            static RecordedMatch Play(Duel game,int steps=1)
            {
                Ready(game);
                Scenario.Advance(game,steps);
                return game.Recording!.Capture();
            }
            void Case(Scenario.Situation.OriginalOpenings? originals,Action body)=>
                Scenario.Run("original opening control",body,"Tools/scenario.sh suite SCENARIOS",root,silent:true,originals:originals);
            // A private draw searches its public survey and caches the seat
            // layer there. Nothing else in an opening touches that object, so
            // a discarded extra draw stays visible without a product counter.
            static bool Drew(RidgeMap survey)
            {
                var layer=typeof(RidgeMap).GetField("disclosure",
                    System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic) ??
                    throw new InvalidOperationException("Missing the private draw witness.");
                return layer.GetValue(survey)!=null;
            }

            RecordedMatch sibling=null!,another=null!;
            Case(null,()=>
            {
                var survey=Survey();
                Require(!Drew(survey),"A new survey already had a private draw");
                sibling=Play(Battle(survey));
                Require(Drew(survey),"The witness missed an ordinary private draw");
                another=Play(Battle(Survey()));
            });
            var cutBytes=Read(Path.Combine("Tests","Fixtures","Situations",recipe,"original.rcm"));
            var cut=RecordedMatch.Read(cutBytes);
            var original=new[]{cut,sibling};
            Scenario.Situation.OriginalOpenings Openings(params RecordedMatch[] histories)=>new(recipe,cut,histories);
            int Siblings(RecordedMatch restored)
            {
                var after=new[]{restored,RecordedMatch.Read(cutBytes)};
                var usedOld=new HashSet<RecordedMatch>();
                var usedNew=new HashSet<RecordedMatch>();
                Scenario.Situation.ClaimMember(recipe,cut,original,after,usedOld,usedNew);
                return Scenario.Situation.VerifySiblings(recipe,original,after,usedOld,usedNew);
            }
            static void Refuse(Action action,string reason)
            {
                try { action(); }
                catch (InvalidDataException error) when (error.Message.Contains(reason,StringComparison.Ordinal)) { return; }
                throw new InvalidOperationException($"Accepted a substituted original world: {reason}.");
            }

            const string unavailable="Missing, ambiguous or reused original opening", unmatched="Unmatched sibling histories",
                unsupported="Unsupported original opening";

            // Load through the worker's actual setting. Two cases in this one
            // process each receive the complete original evidence.
            string folder=DirectoryFor(Path.Combine(DuelChecks.PhysicalRoot(root),"original-openings"));
            Save(Path.Combine(folder,"member.rcm"),cutBytes);
            Save(Path.Combine(folder,"sibling.rcm"),sibling.Encode());
            const string setting=Scenario.Situation.OriginalOpeningDirectory;
            string? priorOriginals=Environment.GetEnvironmentVariable(setting);
            string? priorCase=Environment.GetEnvironmentVariable(Scenario.CaseRecordingDirectory);
            Scenario.Situation.OriginalOpenings? exhausted=null;
            try
            {
                Environment.SetEnvironmentVariable(setting,folder);
                Environment.SetEnvironmentVariable(Scenario.CaseRecordingDirectory,Home);
                for (int lifetime=0;lifetime<2;++lifetime)
                {
                    var loaded=Scenario.Situation.LoadOriginals("SCENARIOS","ScenarioHarnessChecks.PreparationFramework") ??
                        throw new InvalidOperationException("The qualifying case received no original openings.");
                    Case(loaded,()=>
                    {
                        // Explicit private terrain neither changes nor uses a recording.
                        var pinned=Survey().WithPrivateDeposits();
                        Require(Battle(pinned).CheckpointTerrain.SameDeposits(pinned.ForDeployment()),
                            "An original opening replaced explicit private terrain");
                        var survey=Survey();
                        var game=Battle(survey);
                        Require(!Drew(survey),"The original opening also drew a discarded world");
                        Require(Siblings(Play(game))==1,"The original private draw did not reproduce its sibling.");
                        var reused=Survey();
                        Refuse(()=>Battle(reused),unavailable);
                        Require(!Drew(reused),"A reused opening drew another world");
                        // The superseded order drew a world first. The witness must see it.
                        _=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,rules,false,reused);
                        Require(Drew(reused),"The witness missed a discarded world");
                    });
                    exhausted=loaded;
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable(setting,priorOriginals);
                Environment.SetEnvironmentVariable(Scenario.CaseRecordingDirectory,priorCase);
            }
            // Only carrying the used object itself into another case fails.
            Case(exhausted,()=>Refuse(()=>Battle(Survey()),unavailable));
            // The next ordinary case inherits nothing and draws normally.
            Case(null,()=>
            {
                var survey=Survey();
                var game=Battle(survey);
                Require(Drew(survey),"An ordinary case inherited an original opening");
                Refuse(()=>Siblings(Play(game)),unmatched);
            });
            // A duplicate second request resolves to the same effective
            // roster as an ordinary paired game.
            Case(Openings(original),()=>
            {
                var survey=Survey();
                var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.Custodians,rules,false,survey);
                Require(game.Participants[1].Faction==Side.FarShore && !Drew(survey) && Siblings(Play(game))==1,
                    "The original opening matched requested factions instead of the effective pair.");
            });
            // A correct draw never excuses different execution.
            Case(Openings(original),()=>
            {
                var game=Battle(Survey());
                Refuse(()=>Siblings(Play(game,steps:2)),unmatched);
            });

            // Refuse every changed or implicit input before drawing a world.
            void RefuseOpen(RecordedMatch[] histories,RidgeMap? survey,string reason,Func<RidgeMap?,Duel>? open=null)=>
                Case(Openings(histories),()=>
                {
                    Refuse(()=>(open ?? Battle)(survey),reason);
                    Require(survey==null || !Drew(survey),"A refused opening still drew a world");
                });
            RefuseOpen(original,RidgeMap.Generate(615,true),unavailable);
            // The same seed can name another survey.
            RefuseOpen(original,RidgeMap.Generate(68231,true),unavailable);
            RefuseOpen(original,Survey(),unavailable,ground=>
                Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,RidgeConfig.Standard,false,ground));
            RefuseOpen(original,Survey(),unavailable,ground=>
                Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,rules,false,ground));
            RefuseOpen(original,Survey(),unavailable,ground=>
                Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,rules,true,ground));
            RefuseOpen(original,null,unsupported);
            RefuseOpen(original,Survey(),unsupported,ground=>
                Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:ground));
            RefuseOpen(new[]{cut},Survey(),unavailable);
            RefuseOpen(new[]{cut,sibling,another},Survey(),unavailable,ground=>
                Scenario.Open(Arena.Ridge,Side.Custodians,Side.Custodians,rules,false,ground));

            // Equal public inputs can still hide a different initial state.
            Require(Duel.GuardProjectileSpeed.Min!=Duel.GuardProjectileSpeed.Initial,"Missing alternate opening state");
            using (var recording=Scenario.Record(new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,rules,false,Survey(),
                guardProjectileSpeed:Duel.GuardProjectileSpeed.Min)))
                RefuseOpen(new[]{cut,recording.Capture()},Survey(),"Changed original opening");
            Refuse(()=>Openings(sibling),"original member");
            Refuse(()=>Openings(cut,RecordedMatch.Read(cutBytes),sibling),"original member");

            // The original run indexes its branches in runner order. Reuse
            // the matching bytes even when public criteria and callers repeat.
            const string caller="ordered-control.cs/branch";
            string ordered=DirectoryFor(Path.Combine(DuelChecks.PhysicalRoot(root),"ordered-openings"));
            string archives=DirectoryFor(Path.Combine(ordered,"completed"));
            Scenario.Situation.OpeningWorld Archive(string name,byte[] bytes,string? site)
            {
                Save(Path.Combine(archives,name),bytes);
                return new Scenario.Situation.OpeningWorld(name,Hash(bytes),site);
            }
            var selected=Archive("selected.rcm",cutBytes,caller);
            var first=Archive("z-first.rcm",sibling.Encode(),caller);
            var second=Archive("a-second.rcm",another.Encode(),caller);
            var members=new[]{(Id:recipe,Cut:cut)};
            var indexed=new[]{selected,first,second};
            const string owner="SCENARIOS.ScenarioHarnessChecks.PreparationFramework";
            string index=Path.Combine(ordered,"openings.json");
            Write(ordered,"openings.json",new Scenario.Situation.OpeningIndex(owner,indexed));
            Scenario.Situation.OriginalOpenings Indexed() =>
                Scenario.Situation.ReadOriginalOpenings(owner,archives,index,members);
            Duel OrderedBattle(RidgeMap survey,string origin="branch") =>
                Scenario.Open(Arena.Ridge,Side.Custodians,Side.Custodians,rules,false,survey,
                    origin:origin,source:"ordered-control.cs");

            Case(Indexed(),()=>
            {
                var originalSurvey=Survey();
                var firstRestored=Play(OrderedBattle(originalSurvey));
                var secondRestored=Play(OrderedBattle(originalSurvey));
                Require(!Drew(originalSurvey) && firstRestored.Encode().SequenceEqual(sibling.Encode()) &&
                    secondRestored.Encode().SequenceEqual(another.Encode()),
                    "Repeated public openings lost their exact captured order.");
                Refuse(()=>OrderedBattle(Survey()),"extra indexed original opening invocation");
            });
            Refuse(()=>Case(Indexed(),()=>Play(OrderedBattle(Survey()))),"Missing invocation");
            Case(Indexed(),()=>
            {
                var wrong=Survey();
                Refuse(()=>OrderedBattle(wrong,"another-branch"),"indexed original opening invocation");
                Refuse(()=>OrderedBattle(RidgeMap.Generate(68231,true)),"indexed original opening authority");
                Require(!Drew(wrong),"Changed indexed caller drew a private world.");
                Play(OrderedBattle(wrong));
                Play(OrderedBattle(wrong));
            });
            Refuse(()=>Scenario.Situation.ReadOriginalOpenings("SCENARIOS.Other",archives,index,members),"index membership");
            Write(ordered,"duplicate.json",new Scenario.Situation.OpeningIndex(owner,new[]{selected,first,first}));
            Refuse(()=>Scenario.Situation.ReadOriginalOpenings(owner,archives,Path.Combine(ordered,"duplicate.json"),members),
                "repeated or substituted");
            Write(ordered,"changed.json",new Scenario.Situation.OpeningIndex(owner,new[]{
                selected,first with {ArchiveSha256=second.ArchiveSha256},second}));
            Refuse(()=>Scenario.Situation.ReadOriginalOpenings(owner,archives,Path.Combine(ordered,"changed.json"),members),
                "Changed indexed original history bytes");
        }

        internal static void ArchiveControls()
        {
            Scenario.Isolated(() =>
            {
                CheckpointOrigin();
                CapturedMemberClaims();
                ExerciseEnvironment(Histories);
                ExerciseEnvironment(Scenario.Situation.CheckSoloPreparation);
            });
            Console.WriteLine("PASS sealed, staged, forked and legal histories, timeout, verified prefix and private retention");
        }

        private static void Exercise()
        {
            // Expected nested failures and timing belong to their own run.
            // Keep them out of the outer worker's verdict and retain on error.
            var stdout = Console.Out;
            var stderr = Console.Error;
            using var output = new StringWriter();
            var observed=new List<(string Name,object Facts)>();
            void Observe(string name,object facts) => observed.Add((name,facts));
            try
            {
                Console.SetOut(output);
                Console.SetError(output);
                ExerciseEnvironment(path=>RegressPrerequisites(path,Observe));
                ExerciseEnvironment(path=>Regress(path,Observe));
                ExerciseEnvironment(path=>RegressOneCase(path,Observe));
            }
            catch
            {
                string nested = output.ToString();
                stderr.WriteLine("Nested harness output: " + nested.Substring(Math.Max(0, nested.Length - 4096)));
                throw;
            }
            finally { Console.SetOut(stdout); Console.SetError(stderr); }
            foreach(var row in observed)
                Scenario.ObserveOutcome(row.Name,row.Facts,"SCENARIOS.ScenarioHarnessChecks.Run");
            Console.WriteLine("PASS grouped and independently scoped suite reruns");
        }

        internal static void WithPrivateEnvironment(Action<string> check) =>
            Scenario.Isolated(() => ExerciseEnvironment(check));

        private static void ExerciseEnvironment(Action<string> check)
        {
            var temp = Directory.CreateTempSubdirectory("crossing-harness-");
            var values = new[] { "CROSSING_RECORD_DIR", "CROSSING_RECORD_KEEP", "CROSSING_RECORD_SNAPSHOT",
                "CROSSING_RECORD_FINGERPRINT", "CROSSING_FULL_RIDGE", "CROSSING_COAST_SWEEP", "CROSSING_RIDGE_FOCUS" };
            var prior = values.Select(Environment.GetEnvironmentVariable).ToArray();
            try
            {
                string?[] controls = { temp.FullName, "2", "2", "1", "1", "1", null };
                for (int i = 0; i < values.Length; i++) Environment.SetEnvironmentVariable(values[i], controls[i]);
                check(temp.FullName);
            }
            catch { Console.Error.WriteLine("Preserved harness checks in " + temp.FullName); throw; }
            finally { for (int i = 0; i < values.Length; i++) Environment.SetEnvironmentVariable(values[i], prior[i]); }
            temp.Delete(true);
        }

        private static void ChainedNativeRecording(bool interrupted)
        {
            var original = Console.Out;
            using var declarations = new StringWriter();
            try
            {
                Console.SetOut(declarations);
                using var capture = new Scenario.NativeCapture();
                var launch = new ProcessStartInfo();
                Action<string> status = capture.Route(launch, _ => { }, requireCompletion:!interrupted);
                string root = launch.Environment[DuelSession.DeveloperRecordingDirectory]!;
                string directory = DirectoryFor(Path.Combine(root, interrupted ? "failed" : "completed"));
                string file = Path.Combine(directory, "host-" + Guid.NewGuid().ToString("N") + ".rcmc");
                var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, survey:RidgeMap.Generate(68231));
                long operations;
                using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
                using (var writer = new MatchChainWriter(stream))
                using (var recorder = game.Record(3, 2))
                {
                    recorder.ContinueIn(writer, targetBytes:1_024, targetEntries:2);
                    Require(game.Apply(0, new Directive(Maneuver.Commit, 1)) &&
                        game.Apply(1, new Directive(Maneuver.Commit, 1)), "Chained capture admission");
                    for (int step = 0; step < 6; step++) game.Step();
                    if (!interrupted)
                        Require(game.Apply(0, new Directive(Maneuver.Concede)), "Chained capture result");
                    operations = recorder.AbsoluteInputCount;
                    recorder.FinishChain(completed:!interrupted);
                }

                using (var input = MatchChain.OpenPrefix(file))
                {
                    var proof = Scenario.NativeCapture.VerifyPublishedChain(input, interrupted);
                    Require(proof.Segments > 1 && proof.Complete != interrupted && proof.EndTick == game.Tick &&
                        proof.EndApplied == operations && proof.Cursor.VerifiedGame.Winner == game.Winner,
                        "Published chain changed its exact cut or final authority");
                }

                void Rejected(Action verify, string message)
                {
                    try { verify(); }
                    catch (InvalidDataException) { return; }
                    throw new InvalidOperationException(message);
                }

                string note = Path.ChangeExtension(file, ".txt");
                if (interrupted)
                {
                    Rejected(capture.PublishEvidence, "Published an interrupted chain without its companion");
                    Require(declarations.GetStringBuilder().Length == 0, "Failed chain left a partial evidence declaration");
                    HostRecordings.WriteNew(note, System.Text.Encoding.UTF8.GetBytes("Exact interrupted capture control."));
                }
                else status(DuelSession.CaptureSaved);
                capture.PublishEvidence();
                string[] evidence = declarations.ToString().Split('\n');
                Require(evidence.Any(line => line.StartsWith("HOST_EVIDENCE hosts-", StringComparison.Ordinal) &&
                    line.Contains(".rcmc ", StringComparison.Ordinal)), "Native chain omitted from declared evidence");
                if (interrupted)
                    Require(evidence.Any(line => line.Contains(".txt ", StringComparison.Ordinal)),
                        "Interrupted chain companion omitted from declared evidence");

                string preserved = Path.Combine(root, "history.rcmc");
                var copied = Scenario.NativeCapture.CopyPublishedChain(file, preserved, interrupted);
                Require(copied.EndApplied == operations && File.ReadAllBytes(file).AsSpan().SequenceEqual(File.ReadAllBytes(preserved)),
                    "Failure bundle changed the exact native chain");
                using (var input = MatchChain.OpenPrefix(file))
                    Rejected(() => Scenario.NativeCapture.VerifyPublishedChain(input, !interrupted),
                        "The opposite publication status accepted the chain");
                using (var append = new FileStream(file, FileMode.Append, FileAccess.Write)) append.WriteByte(0);
                Rejected(capture.PublishEvidence, "Accepted unsealed bytes in a published chain");
                string invalid = Path.Combine(root, "invalid.rcmc");
                Rejected(() => Scenario.NativeCapture.CopyPublishedChain(file, invalid, interrupted),
                    "Copied a chain with unsealed bytes into a failure bundle");
                Require(!File.Exists(invalid), "An unverified chain had a published bundle path");
            }
            finally { Console.SetOut(original); }
        }
    }
}
