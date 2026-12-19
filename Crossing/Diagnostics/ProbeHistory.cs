#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    // The process supervisor owns its case directory. Never put a private
    // authority snapshot beside a public result, or hash it into the detector.
    internal sealed class ProbeHistory : IDisposable
    {
        private readonly Duel game;
        private readonly MatchRecording capture;
        private readonly string name, reproduce, folder;
        private int checkpoint = -1;
        private string Latest => Path.Combine(folder, "latest.rcm");
        internal static string Root => DirectoryFor(Path.Combine(Home, "probe"));

        internal static string Reproduce(string[] args, string output)
        {
            string worker = Path.ChangeExtension(typeof(Probe).Assembly.Location, OperatingSystem.IsWindows() ? ".exe" : null);
            string path = Path.GetFullPath(output);
            string command = $"CROSSING_RECORD_SNAPSHOT={HostRecordings.SnapshotEvery} "
                + $"CROSSING_RECORD_FINGERPRINT={HostRecordings.FingerprintEvery} "
                + "benchmark/run-comparison.sh --diagnostics --worker " + Quote(worker)
                + " --out " + Quote(path + "-repeat-" + Guid.NewGuid().ToString("N"));
            // Only the existing supervisor can compare a sealed detector
            // signature. Direct invocations and random host draws rerun as-is.
            if (!args.Contains("--host") && File.Exists(Path.Combine(path, "manifest.json")))
                return command + " --replay " + Quote(path);
            int index = Array.IndexOf(args, "--out");
            return command + " -- " + string.Join(" ", args.Where((_, i) => i != index && i != index + 1).Select(Quote));
        }

        internal ProbeHistory(Duel match, string title, string[] args, string output)
        {
            game = match;
            name = title;
            reproduce = Reproduce(args, output);
            folder = NewFolder("failed", Root);
            Write(folder, "invocation.json", new { name, args, reproduce, latest = Latest,
                worker = Hash(File.ReadAllBytes(typeof(Probe).Assembly.Location)),
                replay = "Tools/scenario.sh replay " + Quote(Latest) });
            Probe.Write("recording.json", new { name, folder, reproduce });
            capture = game.Record(HostRecordings.SnapshotEvery, HostRecordings.FingerprintEvery);
            Checkpoint();
        }

        // Keep only the newest sealed state durable while the worker is live.
        // Seeking to that exact mark runs no steps or detector callbacks. The
        // full history is verified from the beginning once monitoring stops.
        internal bool NeedsCheckpoint => checkpoint != capture.LastCheckpoint;

        internal void Checkpoint()
        {
            var history = capture.LastValid();
            var mark = history.Marks.Last(m => m.State != null);
            byte[] bytes = history.Window(mark.Tick, mark.Tick, mark.Applied, mark.Applied).Encode();
            RecordedMatch.Read(bytes).Verify();
            string next = Path.Combine(folder, "next.rcm");
            Save(next, bytes);
            File.Move(next, Latest, true);
            checkpoint = mark.Tick;
        }

        private int verified;

        // MatchCursor.Advance checks every mark, including the opening and
        // final position, exactly as RecordedMatch.Verify does. Never seek past
        // a mark. Notify the watchdog only after actual replay progress.
        private void Verify(RecordedMatch history)
        {
            var cursor = new MatchCursor(history);
            var clock = Stopwatch.StartNew();
            int end = history.EndTick;
            int through = history.StartTick;
            do
            {
                through += Math.Min(Duel.Rate, end - through);
                cursor.Advance(through, through == end ? history.InputCount : history.Position(through));
                if (end == Probe.Completed && through > verified && (through == end || clock.ElapsedMilliseconds >= 250))
                {
                    Probe.Write("verification.json", new { tick = cursor.Tick, end });
                    verified = through;
                    clock.Restart();
                }
            } while (through < end);
        }

        internal void Complete()
        {
            var history = capture.Capture();
            Verify(history);
            string archive = HostRecordings.Store(Root, history, false);
            Probe.Write("recording.json", new { name, archive, reproduce, recording = Summary(history) });
            File.Delete(Latest);
            File.Delete(Path.Combine(folder, "invocation.json"));
            Directory.Delete(folder);
        }

        internal void Failed(Exception error)
        {
            try
            {
                Scenario.Preserve(folder, game, capture, name, error, reproduce, announce:false, verify:Verify);
            }
            catch (Exception storage)
            {
                // The rolling checkpoint and invocation survive an interrupted
                // write. Never replace the original gameplay exception or fault.
                Console.Error.WriteLine("Incomplete diagnostic recording. " + storage.Message);
            }
        }

        public void Dispose() => capture.Dispose();
    }

    public sealed partial class MatchRecording
    {
        // This one injection runs inside Step, after GridAllocate and before
        // production. Replay must never switch on Probe.Hold. Preserve the
        // sealed pre-step segment and stage the resulting state explicitly.
        internal void StagedGridHold()
        {
            var last = marks[marks.Count - 1];
            Staged();
            // Step has already emitted any scheduled hash/snapshot of the
            // injected post-state. Check it immediately AFTER the fixture.
            if (last.Tick == game.Tick && Error == null)
                marks[marks.Count - 1] = new MatchMark(last.Tick, InputCount, last.Hash, last.State);
        }
    }
}
