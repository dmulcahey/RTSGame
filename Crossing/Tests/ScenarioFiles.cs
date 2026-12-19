#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Crossing
{
    // Developer evidence only. Never look in a player library, infer a path
    // from a case name, or use a match-supplied path as an output directory.
    internal static class ScenarioFiles
    {
        private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
        internal static string Home
        {
            get
            {
                string? path = Environment.GetEnvironmentVariable("CROSSING_RECORD_DIR");
                if (string.IsNullOrEmpty(path)) return Path.Combine(Path.GetTempPath(), "Crossing-Scenarios");
                if (!Path.IsPathFullyQualified(path)) throw new IOException("CROSSING_RECORD_DIR must be absolute.");
                return path;
            }
        }

        internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
        internal static byte[] Read(string path, int maximum = RecordedMatch.FileLimit)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length > maximum) throw new InvalidDataException($"File exceeds {maximum} bytes.");
            byte[] bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            return bytes;
        }

        internal static string Text(byte[] bytes) => new UTF8Encoding(false, true).GetString(bytes);
        internal static string Json(object obj) => JsonSerializer.Serialize(obj, Options) + "\n";

        internal static string DirectoryFor(string path) =>
            HostRecordings.PrivateDirectory(Path.GetFullPath(path)).FullName;

        internal static string NewFolder(string category, string? home = null)
        {
            string parent = DirectoryFor(Path.Combine(home ?? Home, category));
            return DirectoryFor(Path.Combine(parent, "run-" + Guid.NewGuid().ToString("N")));
        }

        internal static void Save(string path, byte[] data) => HostRecordings.WriteNew(path, data);

        internal static void Write(string folder, string file, object obj) =>
            Save(Path.Combine(folder, file), Encoding.UTF8.GetBytes(Json(obj)));

        internal static string Quote(string path) => "'" + path.Replace("'", "'\\''") + "'";

        // A damaged archive has no trustworthy clock. A decoded archive
        // which diverges may still have a prefix verifiable from the start.
        // Declarative cases already saved their original bytes in the bundle.
        internal static RecordedMatch OpenArchive(byte[] bytes, bool verify, string? bundle = null)
        {
            RecordedMatch? source = null;
            try
            {
                source = RecordedMatch.Read(bytes);
                if (verify) source.Verify();
                return source;
            }
            catch (Exception fault)
            {
                try
                {
                    string folder = bundle ?? NewFolder("failed");
                    string original = Path.Combine(folder, "original.rcm");
                    if (bundle == null) Save(original, bytes);
                    fault.Data["ScenarioFolder"] = folder;
                    string reproduce = "Tools/scenario.sh verify " + Quote(original);
                    RecordedMatch? prefix = null;
                    if (source != null)
                    {
                        try { prefix = source.VerifiedPrefix(); }
                        catch (Exception error) { Write(folder, "prefix-error.json", new { error.Message }); }
                    }
                    var mark = prefix?.Marks.Last(m => m.State != null);
                    if (prefix != null && mark is MatchMark at)
                    {
                        Save(Path.Combine(folder, "history.rcm"), prefix.Encode());
                        Save(Path.Combine(folder, "checkpoint.rcm"),
                            prefix.Window(at.Tick, at.Tick, at.Applied, at.Applied).Encode());
                    }
                    Write(folder, "failure.json", new {
                        name = "source", recording = Hash(bytes), failingTick = (int?)null,
                        expected = "A compatible recording with a verified history", actual = fault.Message,
                        reason = fault.GetType().Name, reproduce, lastValidOperation = prefix?.InputCount,
                        lastValidTick = prefix?.EndTick, checkpoint = mark?.Tick, checkpointOperation = mark?.Applied
                    });
                }
                catch (Exception storage)
                {
                    Console.Error.WriteLine("Could not retain complete source evidence. " + storage.Message);
                }
                throw;
            }
        }

        internal static object Summary(RecordedMatch match)
        {
            var game = match.Fork(match.StartTick, 0);
            return new {
                revision = RecordedMatch.GameRevision, simulation = Duel.SimulationVersion, state = match.StateVersion,
                archive = match.SourceVersion, rate = Duel.Rate, arena = game.Map.ToString(), game.BoardCode,
                game.FreeSites, match.WorldScale, game.StartDraw, match.Seed, rulesVersion = RidgeConfig.Version,
                presetVersion = game.Config.PresetVersion, layoutVersion = RidgeMap.Version,
                rules = game.Config.Digest, west = game.West.ToString(),
                east = game.East.ToString(), game.Solo, game.CanWatch, match.Staged, match.StartTick, match.EndTick,
                match.InputCount, match.CheckpointCount, match.FingerprintCount,
                match.SnapshotEvery, match.FingerprintEvery, match.FinalFingerprint
            };
        }

        internal static object Recent(RecordedMatch history, Duel game, int? applied = null)
        {
            var inputs = history.Inputs.Take(applied ?? history.InputCount).TakeLast(24).Select(i => new {
                i.Tick, i.Seat, origin = i.Origin.ToString(), action = i.Order.Action.ToString(),
                i.Order.Unit, i.Order.X, i.Order.Y, i.Order.Heading, i.Order.Flags, i.Order.X2, i.Order.Y2, i.Accepted
            }).ToArray();
            var seats = new[] {0, 1}.Select(seat =>
            {
                var v = game.View(seat);
                return new {
                    seat, v.Stock, v.Rare, v.PowerDemand, v.PowerSupply, v.ResearchTicks, v.ConfigRevision,
                    producers = v.Units.Where(a => a.Seat == seat && (a.Queued > 0 || a.State == Work.Blocked))
                        .Select(a => new { a.Id, kind = a.Kind.ToString(), state = a.State.ToString(), a.QueueTicks,
                            a.DeployTicks, a.PaidAlloy, a.PaidRare, tickets = a.Jobs.Select(j => j.Id).ToArray() }).ToArray(),
                    events = v.Events.TakeLast(16).Select(e => new { e.Serial, e.Tick, e.Source, e.Target,
                        e.Damage, e.Repaired, e.Lethal }).ToArray()
                };
            }).ToArray();
            return new { game.Tick, game.Paused, game.Winner, game.ConfigRevision, rules = game.Config.Encode(), inputs, seats };
        }

        // A failed step can leave the live object graph half-mutated. Keep
        // its diagnostics separate from the last verified replay position.
        internal static void Diagnose(string folder, RecordedMatch history, Duel? live, string name,
            Exception error, string reproduce, string? expected = null, bool announce = true, RecordedMatch? attempted = null, bool related = false)
        {
            var mark = history.Marks.Last(m => m.State != null);
            Save(Path.Combine(folder, "checkpoint.rcm"), history.Window(mark.Tick, mark.Tick, mark.Applied, mark.Applied).Encode());
            string replay = "Tools/scenario.sh replay " + Quote(Path.Combine(folder, "history.rcm")) + " --at " + history.EndTick;
            Write(folder, "failure.json", new {
                name, failingTick = related ? (int?)null : live?.Tick ?? history.EndTick, related, operation = attempted?.InputCount ?? history.InputCount, lastValidOperation = history.InputCount,
                checkpoint = mark.Tick, checkpointOperation = mark.Applied, expected,
                actual = error.Data["Actual"] ?? error.Message, message = error.Message, reason = error.GetType().Name, reproduce, replay,
                recording = Summary(history)
            });
            try { Write(folder, "recent.json", Recent(attempted ?? history, live ?? history.Fork(history.EndTick))); }
            catch (Exception e) { Write(folder, "observation-error.json", new { e.Message }); }
            if (announce) Console.Error.WriteLine(related ? $"Retained related history for {name}\n{reproduce}" :
                $"Retained {name} at tick {live?.Tick ?? history.EndTick}\n{reproduce}");
        }
    }
}
