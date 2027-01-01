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

        private static Duel Ready(bool solo = false)
        {
            var game = new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, solo: solo);
            for (int seat = 0; seat < game.SeatCount; seat++)
                Scenario.Order(game, seat, new Directive(Maneuver.Commit, 1));
            return game;
        }

        internal static void Progress()
        {
            ScenarioHarnessChecks.WithPrivateEnvironment(root =>
            {
                var observed = Ready();
                // A fresh draw may choose different private deposits. Share
                // the immutable opening and restore a separate world per arm.
                var opening = observed.CaptureCheckpoint();
                Compare(root, observed, opening);
                RefuseForeignPaths(root, opening);
            });
            Console.WriteLine("PASS bounded private progress at tick two, identical observed and unobserved state, interruption and path refusal");
        }

        private static void FailureDiagnostic(Duel game)
        {
            const string prefix = "SCENARIO_PRIMARY_FAILURE ";
            const string expected = "Rival return across reopened deck";
            using var output = new StringWriter();
            var failure = Scenario.Timeout(game, expected);
            Require(failure.Message.Contains('/'), "Timeout control no longer exercises redacted state");
            Scenario.ReportPrimaryFailure(failure, "SCENARIOS", "Progress", output);
            Scenario.ReportPrimaryFailure(failure, "SCENARIOS", "Progress", output);
            string line = output.ToString().TrimEnd();
            Require(line.StartsWith(prefix, StringComparison.Ordinal), "Missing primary failure marker");
            using (var document = JsonDocument.Parse(line[prefix.Length..]))
            {
                var row = document.RootElement;
                Require(row.GetProperty("schema").GetInt32() == 2 &&
                    row.GetProperty("assertion").GetString() == expected &&
                    row.GetProperty("failingTick").GetInt32() == game.Tick &&
                    row.GetProperty("message").ValueKind == JsonValueKind.Null,
                    "First failure lost its assertion or disclosed protected details");
            }
            output.GetStringBuilder().Clear();
            var foreign = Scenario.Assertion("first line /private/value", "/private/predicate");
            Scenario.ReportPrimaryFailure(foreign, "SCENARIOS", "Progress", output);
            using var redacted = JsonDocument.Parse(output.ToString()[prefix.Length..]);
            Require(redacted.RootElement.GetProperty("assertion").ValueKind == JsonValueKind.Null &&
                redacted.RootElement.GetProperty("message").ValueKind == JsonValueKind.Null &&
                redacted.RootElement.GetProperty("failingTick").ValueKind == JsonValueKind.Null,
                "Path-bearing or unavailable assertion fields were disclosed");
        }

        internal static void TimingBoundaries()
        {
            ScenarioHarnessChecks.WithPrivateEnvironment(_ => CompareTiming());
            Console.WriteLine("PASS committed, held, restored, replayed and unattributed scenario timing controls");
        }

        private static void CompareTiming()
        {
            RecordedMatch saved;
            RidgeMap terrain;
            using (var timing = Scenario.MeasureTiming("timing-control"))
            {
                var source = Ready(solo: true);
                terrain = source.CheckpointTerrain;
                using var prefix = source.Record();
                var pause = new Directive(Maneuver.Pause, 1);
                Require(source.Tick == 0 && !source.Apply(0, pause) && !source.Paused,
                    "Solo Admin accepted a pause before the first tick");
                source.Step();
                Require(source.Tick == 1 && source.Apply(0, pause) && source.Paused &&
                    source.Apply(0, new Directive(Maneuver.Pause, 0)) && !source.Paused,
                    "Solo Admin did not pause and resume after the first tick");
                saved = prefix.Capture();
                var game = saved.Fork(saved.EndTick);
                using var history = game.Continue(saved);
                Scenario.StartTimedGameplay(game);
                game.Step();
                Scenario.Order(game, 0, new Directive(Maneuver.Pause, 1));
                game.Step();
                Require(!game.Apply(0, new Directive(Maneuver.Step, 1)), "Malformed finite step was accepted");
                Scenario.Order(game, 0, new Directive(Maneuver.Step));
                game.Step();
                history.Capture().Verify();
                var result = timing.Read(passed: true);
                Require(game.Tick == 3 && result.Complete && result.SetupTicks == 1 && result.LiveTicks == 2 &&
                    result.HeldSteps == 1 && result.AcceptedOrders == 2 && result.RejectedOrders == 1 &&
                    result.VerifyUs > 0 && result.WallUs >= result.LiveUs,
                    "Timing credited a restore, held step or replay, or missed committed gameplay");
            }

            MatchCursor ReplayAt(int tick, int applied = -1) =>
                saved.Timeline.Open(saved.Timeline.At(tick, applied), terrain);
            Duel Restore() => ReplayAt(saved.EndTick).VerifiedGame;

            using (var timing = Scenario.MeasureTiming("timing-unattributed-control"))
            {
                var game = Restore();
                var other = Restore();
                Scenario.StartTimedGameplay(game);
                game.Step();
                other.Step();
                var result = timing.Read(passed: true);
                Require(!result.Complete && result.LiveTicks == 1 && result.Reason == "unattributed-live-step",
                    "A second world's step produced a complete measurement");
            }

            using (var timing = Scenario.MeasureTiming("timing-named-branches"))
            {
                var first = Restore();
                using (Scenario.TimedGameplay(first, "first"))
                {
                    first.Step();
                    using (new Scenario.Edit(first))
                    using (new Scenario.Edit(first)) { }
                    first.Step();
                }
                var setup = Restore();
                setup.Step();
                Require(setup.Apply(0, new Directive(Maneuver.Pause, 1)), "Missing explicit setup order");
                var second = Restore();
                using (Scenario.TimedGameplay(second, "second"))
                {
                    using (Scenario.TimingVerification())
                    {
                        var replay = ReplayAt(saved.StartTick, 0);
                        replay.Advance(saved.EndTick, saved.InputCount);
                        Require(replay.Tick == saved.EndTick && replay.Tick > saved.StartTick &&
                            replay.Applied == saved.InputCount && saved.InputCount >= 3,
                            "Replay timing control never exercised both authority hooks");
                    }
                    second.Step();
                }
                var result = timing.Read(passed: true);
                Require(result.Complete && result.SetupTicks == 1 && result.LiveTicks == 3 &&
                    result.HeldSteps == 0 && result.AcceptedOrders == 0 && result.RejectedOrders == 0 &&
                    result.VerifyUs > 0 && result.WallUs >= result.LiveUs + result.VerifyUs,
                    "Named branches lost live work or credited setup, edits or replay");
            }

            void RejectTiming(string reason, Action<Duel> test)
            {
                using var timing = Scenario.MeasureTiming("timing-named-adverse");
                var game = Restore();
                test(game);
                var result = timing.Read(passed: true);
                Require(!result.Complete && result.Reason == reason, "Timing accepted " + reason);
            }

            RejectTiming("multiple-or-nested-gameplay-boundaries", game =>
            {
                using (Scenario.TimedGameplay(game, "first")) game.Step();
                using (Scenario.TimedGameplay(game, "first")) { }
            });
            RejectTiming("multiple-or-nested-gameplay-boundaries", game =>
            {
                using var first = Scenario.TimedGameplay(game, "first");
                using var nested = Scenario.TimedGameplay(game, "nested");
                game.Step();
            });
            RejectTiming("fixture-edit-during-gameplay", game =>
            {
                using var scope = Scenario.TimedGameplay(game, "first");
                using (new Scenario.Edit(game)) game.Step();
            });
            RejectTiming("fixture-edit-during-gameplay", game =>
            {
                using var scope = Scenario.TimedGameplay(game, "first");
                using (new Scenario.Edit(game)) game.Apply(0, new Directive(Maneuver.Pause, 1));
            });
            RejectTiming("unattributed-live-order", game =>
            {
                using (Scenario.TimedGameplay(game, "first")) game.Step();
                game.Apply(0, new Directive(Maneuver.Pause, 1));
            });
            RejectTiming("unattributed-live-work", game =>
            {
                using var scope = Scenario.TimedGameplay(game, "first");
                using (Scenario.TimingVerification()) game.Step();
            });
            foreach (bool withinBranch in new[] { false, true })
            foreach (bool replayScope in new[] { false, true })
            foreach (bool step in new[] { false, true })
            {
                RejectTiming("unattributed-live-work", game =>
                {
                    var alternate = Restore();
                    using (Scenario.TimedGameplay(game, "first")) game.Step();
                    using var branch = withinBranch ? Scenario.TimedGameplay(game, "second") : default;
                    using var verification = replayScope
                        ? Scenario.TimingReplay(ReplayAt(saved.StartTick, 0))
                        : Scenario.TimingVerification();
                    if (step)
                    {
                        alternate.Step();
                        Require(alternate.Tick == saved.EndTick + 1, "Missing alternate step control");
                    }
                    else
                        Require(alternate.Apply(0, new Directive(Maneuver.Pause, 1)),
                            "Missing alternate order control");
                });
            }
            RejectTiming("no-measurable-live-ticks", game =>
            {
                using var scope = Scenario.TimedGameplay(game, "first");
                using var edit = new Scenario.Edit(game);
            });
            using (var timing = Scenario.MeasureTiming("timing-unclosed"))
            using (Scenario.TimedGameplay(Restore(), "unclosed"))
            {
                var result = timing.Read(passed: true);
                Require(!result.Complete && result.Reason == "unattributed-live-work",
                    "An unclosed gameplay boundary produced a complete result");
            }
        }

        private static void Compare(string root, Duel observed, Duel.RecordingCheckpoint setup)
        {
            string published = Path.Combine(root, ScenarioRecent.Filename);
            long clock = 0;
            byte[] openingState = observed.SaveState();
            var control = setup.Restore();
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
            FailureDiagnostic(control);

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

        private static void RefuseForeignPaths(string root, Duel.RecordingCheckpoint setup)
        {
            string blocked = ScenarioFiles.DirectoryFor(Path.Combine(root, "blocked"));
            string target = Path.Combine(blocked, ScenarioRecent.Filename);
            string pending = target + ".partial";
            File.WriteAllText(pending, "interrupted foreign publication");
            var game = setup.Restore();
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
