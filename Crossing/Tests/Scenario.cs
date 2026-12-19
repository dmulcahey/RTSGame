#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    // One scope per case, including all seats and paired counterfactuals.
    // Only the checks assemblies compile fixture and failure operations.
    internal sealed class Scenario
    {
        private sealed class Trace
        {
            internal readonly Duel Game;
            internal readonly MatchRecording Capture;
            internal readonly string Origin;
            internal RecordedMatch? Sealed;
            internal Exception? Error;
            internal Trace(Duel game, MatchRecording capture, string origin)
            { Game = game; Capture = capture; Origin = origin; }
        }

        private static readonly AsyncLocal<Scenario?> current = new();
        private readonly string name, reproduce;
        private readonly List<Trace> matches = new();
        private readonly string? output;
        private readonly bool quiet;
        private static string DefaultReproduction => current.Value?.reproduce ?? "Tools/scenario.sh suite RIDGE_FOCUS";

        private Scenario(string title, string replay, string? destination, bool silent)
        {
            name = title;
            reproduce = replay;
            output = destination;
            quiet = silent;
        }

        internal static void Probe(Action test)
        {
            if (current.Value == null) test();
            else Run(test);
        }

        internal static void Run(Action test) => Run(test.Method.Name, test, DefaultReproduction);

        internal static void Run(string title, Action test, string replay, string? destination = null, bool silent = false)
        {
            var outer = current.Value;
            var scope = new Scenario(title, replay, destination ?? outer?.output, silent || outer?.quiet == true);
            current.Value = scope;
            try
            {
                test();
                scope.Finish();
            }
            catch (Exception error)
            {
                if (!error.Data.Contains("ScenarioFolder")) scope.Failed(error);
                throw;
            }
            finally
            {
                foreach (var trace in scope.matches) trace.Capture.Dispose();
                current.Value = outer;
            }
        }

        private static Duel Track(Duel game, string origin)
        {
            if (current.Value is Scenario active)
            {
                var capture = game.Record(HostRecordings.SnapshotEvery, HostRecordings.FingerprintEvery);
                active.matches.Add(new Trace(game, capture, origin));
            }
            return game;
        }

        // A case can own its recorder when it needs a specific cadence or a
        // midpoint fork. Keep that same stream for automatic failure evidence.
        internal static MatchRecording Record(Duel game, int snapshotEvery = MatchRecording.DefaultSnapshotEvery,
            int fingerprintEvery = MatchRecording.DefaultFingerprintEvery, bool watch = false, int? seed = null,
            [CallerMemberName] string origin = "")
        {
            var recording = game.Record(snapshotEvery, fingerprintEvery, watch, seed);
            if (current.Value is Scenario active)
            {
                var trace = new Trace(game, recording, origin);
                active.matches.Add(trace);
                recording.OnClose = () =>
                {
                    if (trace.Sealed != null) return;
                    try { trace.Sealed = recording.Capture(); }
                    catch (Exception e) { trace.Error = e; }
                };
            }
            return recording;
        }

        internal static Duel Open(Arena map, Side first, Side second, RidgeConfig? config = null, bool solo = false,
            RidgeMap? survey = null, int deployments = 0, bool freePlacement = true, [CallerMemberName] string origin = "") =>
            Track(new Duel(map, first, second, config, solo, survey, deployments, freePlacement), origin);

        internal static Duel Staged(Duel game, [CallerMemberName] string origin = "")
        {
            game.Inherit(true, game.SourceSeed);
            return Track(game, origin);
        }

        internal static void Audience(Duel game)
        {
            using var edit = new Edit(game);
            game.OpenAudience();
        }

        internal static RidgeWatch Watch(Side west, RidgeConfig config, RidgeMap map, int starts,
            bool freePlacement = true, int speed = RidgeWatch.Minimum, [CallerMemberName] string origin = "")
        {
            var watch = new RidgeWatch(west, config, map, starts, freePlacement) { SpeedTenths = speed };
            Track(watch.WatchFixture, origin);
            return watch;
        }

        internal static Duel Fork(RecordedMatch source, int tick, int applied = -1, [CallerMemberName] string origin = "") =>
            Track(source.Fork(tick, applied), origin);

        // Seal the input immediately before a fixture can replace the state.
        // The replay must still reach that position correctly on its own.
        internal readonly struct Edit : IDisposable
        {
            private readonly Duel game;
            private readonly MatchRecording? capture;
            private readonly int tick;
            internal Edit(Duel game)
            {
                this.game = game;
                tick = game.Tick;
                capture = game.Recording;
                if (capture != null && capture.EditDepth++ == 0) capture.BeforeFixture();
            }
            public void Dispose()
            {
                if (capture == null || --capture.EditDepth > 0) return;
                if (tick == game.Tick) { capture.Staged(); return; }
                // A staged jump in time is a new starting position. Keep the
                // old segment independently replayable, without invented steps.
                var recording = capture;
                var previous = current.Value?.matches.Find(t => t.Capture == recording);
                if (previous == null) throw new InvalidOperationException("Use a separate origin when staging the clock.");
                previous.Sealed = capture.LastValid();
                capture.Dispose();
                Staged(game, previous.Origin);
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

        internal static Exception Timeout(Duel game, string expected)
        {
            var states = new[] {0,1}.Select(seat =>
            {
                var view = game.View(seat);
                var lines = view.Units.Where(u => u.Seat == seat && (u.Queued > 0 || u.State == Work.Blocked))
                    .Select(u => $"{u.Kind} #{u.Id} {u.State} queue {u.QueueTicks} paid {u.PaidAlloy}/{u.PaidRare}");
                return $"seat {seat} stock {view.Stock}/{view.Rare} power {view.PowerSupply}/{view.PowerDemand} " + string.Join(", ", lines);
            });
            var error = new InvalidOperationException($"Expected {expected}. Actual {game.Map} tick {game.Tick}, " +
                $"winner {game.Winner}, ready {game.BothReady}, paused {game.Paused}, " + string.Join(", ", states));
            error.Data["Expected"] = expected;
            error.Data["Match"] = game;
            return error;
        }

        private void Finish()
        {
            if (matches.Count == 0) return;
            string directory = Path.Combine(output ?? Home, "simulator");
            int staged = 0;
            foreach (var trace in matches)
            {
                try
                {
                    if (trace.Error != null) throw trace.Error;
                    var history = trace.Sealed ?? trace.Capture.Capture();
                    history.Verify();
                    if (history.Staged) staged++;
                    HostRecordings.Store(directory, history, false);
                }
                catch (Exception error) { error.Data["Match"] = trace.Game; throw; }
            }
            if (!quiet) Console.WriteLine($"RECORDED {name} {matches.Count} verified, {staged} staged");
        }

        private void Failed(Exception error)
        {
            if (matches.Count == 0) return;
            var focused = error.Data["Match"] as Duel;
            var ordered = matches.AsEnumerable().Reverse().OrderByDescending(t => t.Game == focused).ToArray();
            try
            {
                string folder = NewFolder("failed", output);
                error.Data["ScenarioFolder"] = folder;
                Write(folder, "case.json", new { name, reproduce, matches = ordered.Length });
                for (int i=0; i<ordered.Length; ++i)
                {
                    string dir = i == 0 ? folder : DirectoryFor(Path.Combine(folder, "related-" + i));
                    var trace = ordered[i];
                    Preserve(dir, trace.Game, trace.Capture, name + " · " + trace.Origin,
                        error, reproduce, i == 0 && !quiet, trace.Sealed);
                }
            }
            catch (Exception storage)
            {
                // Never replace the actual failed assertion with a file error.
                Console.Error.WriteLine("Could not retain complete scenario evidence. " + storage.Message);
            }
        }

        internal static void Preserve(string folder, Duel game, MatchRecording capture, string title,
            Exception error, string reproduce, bool announce = true, RecordedMatch? recorded = null, Action<RecordedMatch>? verify = null)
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
            Save(Path.Combine(folder, "history.rcm"), history.Encode());
            Diagnose(folder, history, game, title, error, reproduce, error.Data["Expected"] as string, announce, attempt);
        }
    }
}
