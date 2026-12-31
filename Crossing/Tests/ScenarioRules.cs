#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    // Use the same bounded UTF-8 reader, version checks and keys as Admin.
    internal static class ScenarioRules
    {
        internal static RidgeConfig Load(string? file)
        {
            if (file == null) return RidgeConfig.Standard;
            string error;
            try
            {
                if (RidgePresets.Parse(file, out var config, out error)) return config;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                throw new InvalidDataException(
                    $"Supply a readable, unlinked UTF-8 preset of at most {RidgeConfig.MaxTextLength} bytes.", e);
            }
            throw new InvalidDataException(error);
        }

        internal static string Describe(RidgeConfig config, string? key, string? output)
        {
            // Launch settings have no Tune index in the Admin preset.
            var speed=Duel.GuardProjectileSpeed;
            if(key==speed.Key)
            {
                if(output!=null) throw new ArgumentException("Inspect projectile speed without --output.");
                return Json(new { patrolGeometry=RidgeMountGeometry.Identity(),
                    aimRevision=RidgeMountGeometry.AimRevision, fields=new[]{new {
                        key=speed.Key, group=speed.Group, label=speed.Label, value=speed.Initial,
                        initial=speed.Initial, min=speed.Min, max=speed.Max, step=speed.Step,
                        unit=speed.Suffix, live=speed.Live, actor=false, future=false,
                        scope="match", applies="launch", option="--guard-projectile-speed" }} });
            }
            int first = key == null ? 0 : RidgeConfig.IndexOf(key);
            if (first < 0) throw new ArgumentException("Unknown rule key " + key);
            var fields = Enumerable.Range(first, key == null ? RidgeConfig.Count : 1).Select(index =>
            {
                var f = RidgeConfig.Setting(index);
                return new { index, key = f.Key, group = f.Group, label = f.Label, value = config[index],
                    initial = f.Initial, min = f.Min, max = f.Max, step = f.Step, unit = f.Suffix, live = f.Live,
                    actor = RidgeScope.Supported(index), future = RidgeScope.Renewable(index),
                    role = f.Role?.ToString(), stat = f.Stat.ToString(), faction = f.Faction?.ToString() };
            });
            string result = Json(new { presetVersion = RidgeConfig.Version, digest = config.Digest, fields });
            if (output != null)
            {
                try { Save(output, Encoding.UTF8.GetBytes(config.ExportText())); }
                catch (IOException e) when (File.Exists(output))
                { throw new IOException("Preset output already exists. Choose a new --output file.", e); }
            }
            return result;
        }

        internal const int DefaultSeed = 68231;

        internal static Duel Start(RidgeConfig config, int seed, int starts, bool solo = false, int? guardProjectileSpeed = null)
        {
            // Watch enables scouting for both opponents. Never record a
            // silently normalized version of a requested preset.
            if (!solo && !config.Fog) throw new ArgumentException("AI vs AI recordings require fog=1.");
            var board = RidgeMap.Generate(seed, coverCount:config.CoverCount);
            var game = solo
                ? new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, config, true, board, starts,
                    guardProjectileSpeed:guardProjectileSpeed)
                : new RidgeWatch(Side.Custodians, config, board, starts,
                    guardProjectileSpeed:guardProjectileSpeed).WatchFixture;
            if (!game.Config.Equals(config)) throw new InvalidDataException("Recording rules changed during setup.");
            return game;
        }

        internal static RecordedMatch Capture(RidgeConfig config, int seed, int starts, int ticks, bool solo,
            int? guardProjectileSpeed = null)
            => Capture(Start(config, seed, starts, solo, guardProjectileSpeed), ticks);

        internal static RecordedMatch Capture(Duel game, int ticks)
        {
            using var recording = game.Record(HostRecordings.SnapshotEvery, HostRecordings.FingerprintEvery);
            if (game.Solo)
            {
                // A local human commits once. The production host owns the
                // computer seat, controller cadence, readiness and clock.
                using var host = new DuelHost.MatchPeers(game);
                if (ticks > 0) Scenario.Order(game, 0, new Directive(Maneuver.Commit, 1));
                for (int i = 0; i < ticks && game.Winner < 0; ++i)
                {
                    host.Advance(i == 0);
                    if (game.Tick != i + 1) throw Scenario.Timeout(game, "solo host advance");
                }
            }
            else
                for (int i = 0; i < ticks && game.Winner < 0; ++i) game.WatchTick();
            return recording.Capture();
        }
    }

    public static partial class DuelChecks
    {
        private static void RuleCatalogue()
        {
            var standard = ScenarioRules.Load(null);
            using var catalogue = JsonDocument.Parse(ScenarioRules.Describe(standard, null, null));
            var rows = catalogue.RootElement.GetProperty("fields");
            Require(rows.GetArrayLength() == RidgeConfig.Count, "Incomplete rule catalogue");
            var game = Scenario.Open(Arena.Ridge, Side.Custodians, Side.FarShore, solo:true);
            CapacityStart(game);
            Order(game, 0, Maneuver.Pause, 1);
            var expected = standard.ToArray();
            var future = standard.ToArray();
            for (int i = 0; i < RidgeConfig.Count; ++i)
            {
                var f = RidgeConfig.Setting(i);
                var row = rows[i];
                bool actor = RidgeScope.Supported(i), renewable = RidgeScope.Renewable(i);
                Require(row.GetProperty("index").GetInt32() == i && row.GetProperty("key").GetString() == f.Key &&
                    RidgeConfig.IndexOf(f.Key) == i && row.GetProperty("value").GetInt32() == standard[i] &&
                    row.GetProperty("initial").GetInt32() == f.Initial && standard[i] == f.Initial &&
                    row.GetProperty("min").GetInt32() == f.Min && row.GetProperty("max").GetInt32() == f.Max &&
                    row.GetProperty("step").GetInt32() == f.Step && row.GetProperty("live").GetBoolean() == f.Live &&
                    row.GetProperty("actor").GetBoolean() == actor && row.GetProperty("future").GetBoolean() == renewable,
                    "Wrong rule metadata for " + f.Key);
                int packed = RidgeScope.Pack(i, f.Max);
                Require(!actor || (f.Live && RidgeScope.Index(packed) == i && RidgeScope.Value(packed) == f.Max),
                    "Truncated personal edit for " + f.Key);
                int value = f.Initial == f.Max ? f.Min : f.Max;
                Require(standard.TrySet(i, value, out var changed) && changed[i] == value &&
                    !standard.TrySet(i, f.Min - 1, out _) && !standard.TrySet(i, f.Max + 1, out _) &&
                    (f.Step == 1 || !standard.TrySet(i, f.Min + 1, out _)), "Setup limits for " + f.Key);

                int revision = game.ConfigRevision;
                var edit = new Directive(Maneuver.Tune, i, value, revision);
                Require(!game.Apply(1, edit) && !game.Apply(0, new Directive(Maneuver.Tune, i, f.Max + 1, revision)) &&
                    game.Apply(0, edit) == f.Live && game.ConfigRevision == revision + (f.Live ? 1 : 0),
                    "Wrong live edit decision for " + f.Key);
                if (f.Live) expected[i] = value;
                int quote = f.Live ? f.Initial : value;
                Require(game.Apply(0, new Directive(Maneuver.TuneFuture, i, quote, game.ConfigRevision)) == renewable,
                    "Wrong future edit decision for " + f.Key);
                future[i] = renewable ? quote : expected[i];
            }
            var packet = ShelterPacket(game, 0);
            Require(packet.Config.ToArray().SequenceEqual(expected) && packet.FutureStats.ToArray().SequenceEqual(future) &&
                packet.ConfigRevision == game.ConfigRevision, "Rule edits lost on the wire");
            var speed = Duel.GuardProjectileSpeed;
            using var launch = JsonDocument.Parse(ScenarioRules.Describe(standard, speed.Key, null));
            var field = launch.RootElement.GetProperty("fields")[0];
            Require(field.GetProperty("initial").GetInt32() == speed.Initial &&
                field.GetProperty("min").GetInt32() == speed.Min && field.GetProperty("max").GetInt32() == speed.Max &&
                field.GetProperty("step").GetInt32() == speed.Step && !field.GetProperty("live").GetBoolean(),
                "Guard launch range changed");
            RulePresetFiles();
            Console.WriteLine($"PASS {RidgeConfig.Count} current rule keys, setup, live and future scope, packet and preset");
        }

        private static void RulePresetFiles()
        {
            var temp = Directory.CreateTempSubdirectory("CrossingRuleChecks-");
            try
            {
                string path = Path.Combine(temp.FullName, "rules.txt");
                var maxima = Enumerable.Range(0, RidgeConfig.Count).Select(i => RidgeConfig.Setting(i).Max).ToArray();
                Require(RidgeConfig.TryCreate(maxima, out var full), "Invalid maximum rule values");
                var last = RidgeConfig.Setting(maxima.Length - 1);
                using var selected = JsonDocument.Parse(ScenarioRules.Describe(full, last.Key, path));
                var fields = selected.RootElement.GetProperty("fields");
                Require(fields.GetArrayLength() == 1 && fields[0].GetProperty("key").GetString() == last.Key &&
                    ScenarioRules.Load(path).ToArray().SequenceEqual(maxima), "Key lookup truncated the full preset");
                var windows = full.ExportText().Replace("\r\n", "\n").Replace("\n", "\r\n");
                File.WriteAllText(path, windows, new UTF8Encoding(true));
                Require(ScenarioRules.Load(path).Equals(full), "Largest preset with CRLF and UTF-8 signature");
                File.WriteAllText(path, windows + last.Key + "=" + last.Max);
                try { ScenarioRules.Load(path); throw new Exception("Repeated rule accepted"); }
                catch (InvalidDataException) { }
                try { ScenarioRules.Describe(full, last.Key + "?", null); throw new Exception("Unknown rule accepted"); }
                catch (ArgumentException) { }
                Require(full.TrySet(RidgeConfig.FogIndex, 0, out var clear), "Fog control unavailable");
                try { ScenarioRules.Start(clear, 0, 0); throw new Exception("Silently changed fog during recording"); }
                catch (ArgumentException e) when (e.Message.Contains("fog=1")) { }
            }
            finally { temp.Delete(true); }
        }
    }
}
