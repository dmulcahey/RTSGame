#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    // A regression is self contained. All filenames are fixed here, never
    // supplied by the script. A replay creates a sibling, even after failure.
    internal static class ScenarioCase
    {
        private const int ScriptLimit = 1 << 20;
        private const string Original = "original.json", Archive = "original.rcm", Baseline = "baseline.json";

        private static string[] Conditions(string script)
        {
            using var doc = ScenarioScript.Document(script);
            return doc.RootElement.GetProperty("steps").EnumerateArray()
                .Where(s => s.TryGetProperty("expect", out _) || s.TryGetProperty("waitUntil", out _))
                .Select(s => s.TryGetProperty("expect", out var e) ? "expect " + e.GetRawText() :
                    "wait " + s.GetProperty("waitUntil").GetProperty("expect").GetRawText()).ToArray();
        }

        private static bool MigrationMode(JsonElement row)
        {
            if (!row.TryGetProperty("migrate", out var mode) ||
                mode.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("Missing execution mode. Use migrate with the original inputs and any prior baseline.");
            return mode.GetBoolean();
        }

        internal static string Recheck(string folder, string? output = null)
        {
            string path = Path.GetFullPath(folder);
            string baseline = Path.Combine(path, Baseline);
            // A previously failed comparison can only be retried against the
            // baseline it failed. Deleting the file must not silently accept it.
            string report = Path.Combine(path, "review.json");
            if (File.Exists(report) && File.Exists(baseline))
                throw new InvalidDataException("The regression contains both a baseline and a failed review.");
            bool migrate;
            if (File.Exists(baseline))
            {
                using var success = ScenarioScript.Document(Text(Read(baseline, ScriptLimit)));
                migrate = MigrationMode(success.RootElement);
            }
            else
            {
                if (!File.Exists(report)) throw new InvalidDataException("The regression is missing its original baseline.");
                using var review = ScenarioScript.Document(Text(Read(report, ScriptLimit)));
                var row = review.RootElement;
                migrate = MigrationMode(row);
                baseline = Path.Combine(path, "prior.json");
                bool pinned = row.GetProperty("prior").GetBoolean();
                string? fingerprint = row.TryGetProperty("priorHash", out var prior) ? prior.GetString() : null;
                if (pinned && fingerprint == null)
                    throw new InvalidDataException("Review required. The older failure did not pin its previous baseline.");
                if (pinned != File.Exists(baseline) ||
                    fingerprint != (pinned ? Hash(Read(baseline, ScriptLimit)) : null) ||
                    row.GetProperty("script").GetString() != Hash(Read(Path.Combine(path, Original), ScriptLimit)) ||
                    row.GetProperty("recording").GetString() != Hash(Read(Path.Combine(path, Archive))))
                    throw new InvalidDataException("The retained expectations, original inputs or baseline changed.");
            }
            return Run(Path.Combine(path, Original), Path.Combine(path, Archive), output,
                File.Exists(baseline) ? baseline : null, migrate);
        }

        internal static string Run(string scriptPath, string archivePath, string? output = null, string? prior = null, bool migrate = false)
        {
            byte[] raw = Read(scriptPath, ScriptLimit);
            byte[] bytes = Read(archivePath);
            byte[]? accepted = prior == null ? null : Read(prior, ScriptLimit);
            string folder = NewFolder("regressions", output);
            Save(Path.Combine(folder, Original), raw);
            Save(Path.Combine(folder, Archive), bytes);
            if (accepted != null) Save(Path.Combine(folder, "prior.json"), accepted);
            string replay = "Tools/scenario.sh regress " + Quote(folder);
            RecordedMatch? history = null;
            Duel? current = null;
            string phase = "data";
            string? expected = null;
            int assertions = 0;
            try
            {
                string original = Text(raw);
                string candidate = migrate ? ScenarioUpgrade.Convert(original) : original;
                if (migrate && !Conditions(original).SequenceEqual(Conditions(candidate)))
                    throw new InvalidDataException("Migration changed an existing assertion.");
                byte[] converted = Encoding.UTF8.GetBytes(candidate);
                Save(Path.Combine(folder, "case.json"), converted);
                assertions = ScenarioScript.Assertions(candidate);
                phase = "source";
                // Old recording formats must first agree with ALL original
                // result bits, checkpoints and fingerprint assertions.
                var source = ScenarioArchive.VerifiedCopy(bytes, out var upgraded, folder);
                Save(Path.Combine(folder, "source.rcm"), upgraded);
                if (accepted != null)
                {
                    phase = "pinned inputs";
                    using var doc = ScenarioScript.Document(Text(accepted));
                    var root = doc.RootElement;
                    expected = root.GetProperty("final").GetString();
                    if (root.GetProperty("format").GetInt32() != 1 ||
                        root.GetProperty("script").GetString() != Hash(raw) ||
                        root.GetProperty("recording").GetString() != Hash(bytes) ||
                        root.GetProperty("assertions").GetInt32() != assertions ||
                        string.IsNullOrEmpty(expected))
                        throw new InvalidDataException("The original recording, assertions or baseline changed.");
                }
                phase = "assertions";
                history = ScenarioScript.Run(candidate, source, game => current = game);
                phase = "branch replay";
                byte[] data = history.Encode();
                Save(Path.Combine(folder, "history.rcm"), data);
                var read = RecordedMatch.Read(data);
                read.Verify();
                // Compare the existing end condition in addition to scripted
                // expectations. A passing subset must not hide drift elsewhere.
                if (expected != null && expected != read.FinalFingerprint)
                    throw new InvalidDataException($"Tick {read.EndTick}. Expected {expected}, actual {read.FinalFingerprint}.");
                phase = "baseline";
                Write(folder, Baseline, new {
                    format = 1, migrate, script = Hash(raw), recording = Hash(bytes), assertions,
                    upgradedScript = Hash(converted), upgradedRecording = Hash(upgraded),
                    final = read.FinalFingerprint, first = read.StartTick, last = read.EndTick,
                    evidence = Summary(read), replay
                });
                Console.WriteLine($"PASS {assertions} assertions, ticks {read.StartTick}–{read.EndTick}, {read.FinalFingerprint}\n{folder}");
                return folder;
            }
            catch (Exception error)
            {
                error.Data["ScenarioFolder"] = folder;
                history ??= error.Data["ScenarioRun"] as RecordedMatch;
                Write(folder, "review.json", new { phase, migrate, assertions, expected, actual = error.Message, replay, prior = accepted != null, priorHash = accepted == null ? null : Hash(accepted),
                    script = Hash(raw), recording = Hash(bytes) });
                if (history != null)
                {
                    string path = Path.Combine(folder, "history.rcm");
                    if (!File.Exists(path)) Save(path, history.Encode());
                    Diagnose(folder, history, current, phase, error, replay, expected);
                }
                else Console.Error.WriteLine($"Review {phase} in {folder}\n{replay}");
                throw;
            }
        }
    }
}
