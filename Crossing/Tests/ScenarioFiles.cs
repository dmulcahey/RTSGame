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
        internal static RecordedMatch OpenArchive(byte[] bytes, bool verify, string? bundle = null,
            RidgeMap? openingTerrain = null)
        {
            RecordedMatch? source = null;
            try
            {
                source = openingTerrain == null ? RecordedMatch.Read(bytes)
                    : RecordedMatch.Read(bytes, RidgeScale.Default, out _, openingTerrain:openingTerrain);
                if (verify)
                {
                    if (openingTerrain == null) source.Verify();
                    else Scenario.VerifyHistory(source, null, openingTerrain);
                }
                return source;
            }
            catch (Exception fault)
            {
                RetainSource(bytes, source, fault, bundle);
                throw;
            }
        }

        // Replay and fork seek on demand. Preserve an incompatible opening
        // without making every successful seek replay the whole match.
        internal static T RestoreArchive<T>(byte[] bytes, RecordedMatch source, Func<T> restore)
        {
            try { return restore(); }
            catch (InvalidDataException fault)
            {
                RetainSource(bytes, source, fault, null);
                throw;
            }
        }

        private static void RetainSource(byte[] bytes, RecordedMatch? source, Exception fault, string? bundle)
        {
            try
            {
                string folder = bundle ?? NewFolder("failed");
                string original = Path.Combine(folder, "original.rcm");
                if (bundle == null) Save(original, bytes);
                fault.Data["ScenarioFolder"] = folder;
                string reproduce = "Tools/scenario.sh verify " + Quote(original);
                RecordedMatch? prefix = null;
                (int Tick, int Applied)? failure = null;
                if (source != null)
                {
                    try { prefix = source.VerifiedPrefix(out failure); }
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
                    name = "source", recording = Hash(bytes), failingTick = failure?.Tick, operation = failure?.Applied,
                    expected = "A compatible recording with a verified history", actual = fault.Message,
                    reason = fault.GetType().Name, reproduce, lastValidOperation = prefix?.InputCount,
                    lastValidTick = prefix?.EndTick, checkpoint = mark?.Tick, checkpointOperation = mark?.Applied
                });
                if (prefix != null)
                {
                    try { Write(folder, "recent.json", Recent(prefix, prefix.Fork(prefix.EndTick))); }
                    catch (Exception error) { Write(folder, "observation-error.json", new { error.Message }); }
                }
            }
            catch (Exception storage)
            {
                Console.Error.WriteLine("Could not retain complete source evidence. " + storage.Message);
            }
        }

        // Preserve all 64 bits in JSON tools, including those using binary64 numbers.
        private static string SurveyIdentity(Duel game) =>
            game.CheckpointSurvey.SurveyStamp.ToString("X16", System.Globalization.CultureInfo.InvariantCulture);

        internal static object Summary(RecordedMatch match, RidgeMap? openingTerrain = null)
        {
            var timeline = match.Timeline;
            var game = timeline.Open(timeline.At(match.StartTick, 0), openingTerrain).VerifiedGame;
            bool paired = game.Participants.Paired;
            var participants = paired ? null : Enumerable.Range(0, game.SeatCount).Select(seat =>
            {
                var row = game.Participants[seat];
                var start = game.Deployment![seat];
                return new {
                    row.Id, row.Team, faction = row.Faction.ToString(), controller = row.Controller.ToString(),
                    row.Neutral, row.Sight, row.Control, start.Pad, start.X, start.Y, start.Heading
                };
            }).ToArray();
            return new {
                revision = RecordedMatch.GameRevision, simulation = Duel.SimulationVersion, state = match.StateVersion,
                game.BoardVersion, aimRevision=RidgeMountGeometry.AimRevision,
                guardSpeedMmPerSecond=match.GuardSpeedMmPerSecond,
                patrolGeometry=RidgeMountGeometry.Identity(),
                archive = match.SourceVersion, rate = Duel.Rate, arena = game.Map.ToString(), game.BoardCode, SurveyStamp = SurveyIdentity(game),
                game.FreeSites, StartDraw = paired ? game.StartDraw : (int?)null,
                paired, game.SeatCount, participants, match.Seed, rulesVersion = RidgeConfig.Version,
                layoutVersion = RidgeMap.Version,
                rules = game.Config.Digest, west = paired ? game.West.ToString() : null,
                east = paired ? game.East.ToString() : null, game.Solo, game.CanWatch, match.Staged, match.StartTick, match.EndTick,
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
            var seats = Enumerable.Range(0, game.SeatCount).Select(seat =>
            {
                var v = game.View(seat);
                return new {
                    seat, v.Stock, v.Rare, v.PowerDemand, v.PowerSupply, v.ResearchTicks, v.ConfigRevision,
                    producers = v.Units.Where(a => a.Seat == seat && (a.Queued > 0 || a.State == Work.Blocked))
                        .Select(a => new { a.Id, kind = a.Kind.ToString(), state = a.State.ToString(), a.QueueTicks,
                            a.DeployTicks, a.PaidAlloy, a.PaidRare, tickets = a.Jobs.Select(j => j.Id).ToArray() }).ToArray(),
                    events = v.Events.TakeLast(16).Select(e => new { e.Serial, e.Tick, e.Source, e.Target,
                        e.Damage, e.Repaired, e.Lethal, Outcome = e.Outcome.ToString(),
                        Phase=e.Phase.ToString(), e.LaunchSerial, e.BoreX, e.BoreY, e.BoreZ, e.X, e.Y, e.Z, e.TX, e.TY, e.TZ }).ToArray()
                };
            }).ToArray();
            return new { game.Tick, game.Paused, game.Winner, game.ActiveMask, game.ConfigRevision,
                simulation = Duel.SimulationVersion, guardSpeedMmPerSecond=game.GuardSpeedMmPerSecond,
                game.BoardCode, SurveyStamp = SurveyIdentity(game), game.BoardVersion, aimRevision=RidgeMountGeometry.AimRevision,
                patrolGeometry=RidgeMountGeometry.Identity(),
                rules = game.Config.Encode(), inputs, seats };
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
