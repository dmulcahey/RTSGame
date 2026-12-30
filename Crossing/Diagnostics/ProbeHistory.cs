#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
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

        // A blueprint identifies public geography only. Keep the small origin
        // section of the production recording in the private scenario store.
        // A repeat recreates deployment and executes every decision afresh.
        internal static RidgeMap Opening(RidgeMap survey, Side west)
        {
            var roster = RidgeRoster.Pair(west, RidgeSeats.OtherFaction(west), false);
            var root = DirectoryFor(Path.Combine(Root, "openings"));
            string? key = Environment.GetEnvironmentVariable("CROSSING_PROBE_ORIGIN");
            RidgeMap map;
            if (key == null)
            {
                map = survey.ForRoster(roster).WithPrivateDeposits();
                using var buffer = new MemoryStream();
                using var output = new BinaryWriter(buffer);
                _ = new RidgeMap.Layers(new MatchStream(output), map, map.Scale, roster);
                output.Flush();
                byte[] bytes = buffer.ToArray();
                key = Hash(bytes);
                Save(Path.Combine(root, key), bytes);
            }
            else
            {
                if (key.Length != 64 || !key.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F'))
                    throw new InvalidDataException("Invalid private opening identity.");
                var path = Path.Combine(root, key);
                if (new FileInfo(path).LinkTarget != null)
                    throw new InvalidDataException("Linked private opening.");
                // Survey fields, stamp, deposit version and count, four words per row.
                byte[] bytes = Read(path, sizeof(int)*(RidgeMap.Fields+2+4*RidgeLayout.MaxSites)+sizeof(ulong));
                if (Hash(bytes) != key) throw new InvalidDataException("Private opening changed.");
                using var buffer = new MemoryStream(bytes, false);
                using var input = new BinaryReader(buffer);
                map = new RidgeMap.Layers(new MatchStream(input), null, survey.Scale, roster).Survey;
                if (buffer.Position != buffer.Length || !map.SameSurvey(survey))
                    throw new InvalidDataException("Private opening does not match the requested survey.");
            }
            Probe.Write("opening.json", new { key });
            return map;
        }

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
            capture.OnClose = capture.UnpackFixtures;
            Checkpoint();
        }

        internal bool AfterStep()
        {
            capture.PackPastFixtures();
            return checkpoint != capture.LastCheckpoint;
        }

        // Write the newest sealed state without advancing the game or
        // replaying the detectors. Verify the full history when monitoring ends.
        internal void Checkpoint()
        {
            var history = capture.ProbeCheckpoint();
            byte[] bytes = history.Encode();
            RecordedMatch.Read(bytes).Verify();
            string next = Path.Combine(folder, "next.rcm");
            Save(next, bytes);
            File.Move(next, Latest, true);
            checkpoint = history.EndTick;
        }

        internal static Action<int,int> Progress()
        {
            int verified = 0;
            var clock = Stopwatch.StartNew();
            return (tick,end) =>
            {
                if (end != Probe.Completed || tick <= verified || (tick != end && clock.ElapsedMilliseconds < 250))
                    return;
                Probe.Write("verification.json", new { tick, end });
                verified = tick;
                clock.Restart();
            };
        }

        private readonly Action<int,int> progress = Progress();
        private void Verify(RecordedMatch history) => Scenario.VerifyHistory(history, progress);

        internal void Complete()
        {
            capture.UnpackFixtures();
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
                capture.UnpackFixtures();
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
        // A long injection can stage a complete state on every tick. Keep
        // those bytes out of the live game's retained-memory measurements.
        // Reserve has already charged the FULL payload against the archive
        // limit. No operation, mark, fingerprint or index is discarded.
        private sealed class PackedFixtures
        {
            internal readonly List<(int Index, int Length)> Entries = new();
            internal readonly MemoryStream Bytes = new();
            internal readonly DeflateStream Writer;
            internal PackedFixtures() => Writer = new DeflateStream(Bytes, CompressionLevel.Fastest, true);
        }
        private PackedFixtures? packed;
        private int scanned;

        // Only ProbeHistory owns this recorder. A same-tick edit still needs
        // the original bytes for Staged's duplicate comparison.
        internal void PackPastFixtures()
        {
            if (closed) return;
            for (; scanned < inputs.Count && inputs[scanned].Tick < game.Tick; ++scanned)
            {
                var item = inputs[scanned];
                if (item.Origin != InputOrigin.Fixture) continue;
                packed ??= new PackedFixtures();
                byte[] state = item.Data!;
                packed.Writer.Write(state);
                packed.Entries.Add((scanned, state.Length));
                inputs.Amend(scanned,new MatchInput(item.Tick,item.Seat,item.Order,item.Origin,item.Accepted));
            }
        }

        // Restore the canonical recording before Capture or LastValid, for
        // successes and failures alike. No private codec crosses the archive
        // boundary, and verification still runs from the opening position.
        internal void UnpackFixtures()
        {
            if (packed == null) return;
            packed.Writer.Dispose();
            packed.Bytes.Position = 0;
            using var reader = new DeflateStream(packed.Bytes, CompressionMode.Decompress, true);
            foreach (var (index, length) in packed.Entries)
            {
                var item = inputs[index];
                var state = new byte[length];
                reader.ReadExactly(state);
                inputs.Amend(index,new MatchInput(item.Tick,item.Seat,item.Order,item.Origin,item.Accepted,state));
            }
            if (reader.ReadByte() != -1) throw new InvalidDataException("Unexpected diagnostic fixture data.");
            packed.Bytes.Dispose();
            packed = null;
        }

        // A durable checkpoint is a single sealed state, independent of the
        // earlier fixture payloads and any edits later in the same tick.
        internal RecordedMatch ProbeCheckpoint()
        {
            var mark = marks.Prefix.Last(m => m.HasState);
            var opening = mark.Rebase(mark.Applied);
            return new RecordedMatch(default(MatchInputs), new[] { opening }, interval, frequency, seed,
                stagedAtStart || inputs.Current.Slice(0,mark.Applied).Any(i => i.Origin == InputOrigin.Fixture),
                scale:game.Scale);
        }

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
                marks[marks.Count - 1] = new MatchMark(last.Tick,InputCount,last.Hash,last.Block,last.StateBytes);
        }
    }
}
