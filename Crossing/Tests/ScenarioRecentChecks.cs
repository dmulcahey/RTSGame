#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal void StageRecentScenarioService(int count)
        {
            using var edit = new Scenario.Edit(this);
            var source = units.First(u => u.Seat == 0 && u.Kind == Hull.Worker);
            var target = units.First(u => u.Seat == 0 && u.Kind == Hull.Base);
            for (int i = 0; i < count; i++) RidgeServiceEvent(source, target, 1);
        }
    }

    internal static class ScenarioRecentChecks
    {
        private static void Require(bool passed, string reason)
        {
            if (!passed) throw Scenario.Assertion(reason, null);
        }

        private static Duel Ready()
        {
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore);
            for (int seat = 0; seat < game.SeatCount; seat++)
                Scenario.Order(game, seat, new Directive(Maneuver.Commit, 1));
            return game;
        }

        internal static void Run()
        {
            var root = Directory.CreateTempSubdirectory("crossing-recent-");
            try
            {
                Compare(root.FullName);
                RefuseForeignPaths(root.FullName);
            }
            catch
            {
                Console.Error.WriteLine("Preserved scenario recent-state control outputs in the test temp directory.");
                throw;
            }
            root.Delete(true);
            Console.WriteLine("PASS bounded private progress at tick two, identical observed and unobserved state, interruption and path refusal");
        }

        private static void Compare(string root)
        {
            string published = Path.Combine(root, ScenarioRecent.Filename);
            long clock = 0;
            var observed = Ready();
            // The survey proposal can resolve different private deposits on each new match.
            byte[] openingState = observed.SaveState();
            var control = observed.CaptureCheckpoint().Restore();
            Require(openingState.SequenceEqual(control.SaveState()), "Restore changed the shared observation control");
            using var observedHistory = observed.Record();
            using var controlHistory = control.Record();
            var sink = new ScenarioRecent(root, () => clock);
            observedHistory.ObserveRecent(sink);
            byte[] opening = File.ReadAllBytes(published);
            using (var document = JsonDocument.Parse(opening))
                Require(document.RootElement.GetProperty("Tick").GetInt32() == 0, "Initial live observation is absent");

            // Stage one seat's service publications before the real ticks.
            // Their count, timestamps, and permitted audience are independent expectations.
            observed.StageRecentScenarioService(20);
            control.StageRecentScenarioService(20);
            observed.Step();
            control.Step();
            Require(opening.SequenceEqual(File.ReadAllBytes(published)), "Wrote another sample inside the time bound");

            clock = 1_000;
            observed.Step();
            control.Step();
            byte[] settled = File.ReadAllBytes(published);
            using (var document = JsonDocument.Parse(settled))
            {
                var report = document.RootElement;
                var seats = report.GetProperty("seats");
                var events = seats[0].GetProperty("events");
                Require(report.GetProperty("schema").GetInt32() == 1 && report.GetProperty("Tick").GetInt32() == 2 &&
                    seats.GetArrayLength() == 2 && seats[0].GetProperty("seat").GetInt32() == 0 &&
                    seats[1].GetProperty("seat").GetInt32() == 1 && seats[1].GetProperty("events").GetArrayLength() == 0,
                    "Committed tick or private event audience is incorrect");
                Require(events.GetArrayLength() == 16 &&
                    events.EnumerateArray().Select(row => row.GetProperty("Serial").GetInt64())
                        .SequenceEqual(Enumerable.Range(5, 16).Select(serial => (long)serial)) &&
                    events.EnumerateArray().All(row => row.EnumerateObject().Count() == 4 &&
                        row.GetProperty("Tick").GetInt32() == 0 && row.GetProperty("Phase").GetString() == "Instant" &&
                        row.GetProperty("Outcome").GetString() == "None") && report.EnumerateObject().Count() == 7,
                    "Event suffix was unbounded or disclosed extra event or match fields");
            }
            Require(observed.SaveState().SequenceEqual(control.SaveState()) &&
                observedHistory.Capture().FinalFingerprint == controlHistory.Capture().FinalFingerprint,
                "Diagnostic observation changed state or the recording fingerprint");

            if (!OperatingSystem.IsWindows())
            {
                const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                Require((File.GetUnixFileMode(published) & ~owner) == 0, "Snapshot is readable outside its owner");
            }
            Require(!File.Exists(published + ".partial"), "A successful atomic publication left a partial");

            clock = 2_000;
            void Interrupt(RidgePhase phase)
            {
                if (phase == RidgePhase.Travel) throw new InvalidOperationException("Interrupted recent-state control");
            }
            observed.PhaseChanged += Interrupt;
            try
            {
                observed.Step();
                throw Scenario.Assertion("The interruption control did not fail", null);
            }
            catch (InvalidOperationException error) when (error.Message == "Interrupted recent-state control")
            {
                Require(observed.Phase == RidgePhase.Interrupted && settled.SequenceEqual(File.ReadAllBytes(published)),
                    "An interrupted tick replaced the last committed observation");
            }
            finally { observed.PhaseChanged -= Interrupt; }

            sink.Stop();
            clock = 3_000;
            controlHistory.ObserveRecent(sink);
            control.Step();
            Require(settled.SequenceEqual(File.ReadAllBytes(published)), "A closed observation scope still published");
        }

        private static void RefuseForeignPaths(string root)
        {
            string blocked = ScenarioFiles.DirectoryFor(Path.Combine(root, "blocked"));
            string target = Path.Combine(blocked, ScenarioRecent.Filename);
            string pending = target + ".partial";
            File.WriteAllText(pending, "interrupted foreign publication");
            var game = Ready();
            var sink = new ScenarioRecent(blocked, () => 0);
            using var capture = game.Record();
            capture.ObserveRecent(sink);
            game.Step();
            Require(game.Tick == 1 && !File.Exists(target) && File.ReadAllText(pending) == "interrupted foreign publication",
                "Unavailable diagnostics replaced another writer's work or blocked the simulation");

            string stale = ScenarioFiles.DirectoryFor(Path.Combine(root, "stale"));
            string existing = Path.Combine(stale, ScenarioRecent.Filename);
            File.WriteAllText(existing, "different invocation");
            capture.ObserveRecent(new ScenarioRecent(stale, () => 0));
            Require(File.ReadAllText(existing) == "different invocation" && !File.Exists(existing + ".partial"),
                "A fresh observation writer adopted pre-existing output");
        }
    }
}
