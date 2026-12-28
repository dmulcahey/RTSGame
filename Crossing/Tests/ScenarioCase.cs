#nullable enable
using System;
using System.IO;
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

        private const int Format = 2;

        private static void CheckFormat(JsonElement row)
        {
            if (!row.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.Number ||
                !format.TryGetInt32(out int version) || version != Format)
                throw new InvalidDataException($"Expected regression format {Format}.");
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
            if (!File.Exists(baseline))
            {
                if (!File.Exists(report)) throw new InvalidDataException("The regression is missing its original baseline.");
                using var review = ScenarioScript.Document(Text(Read(report, ScriptLimit)));
                var row = review.RootElement;
                CheckFormat(row);
                baseline = Path.Combine(path, "prior.json");
                bool pinned = row.GetProperty("prior").GetBoolean();
                if (!row.TryGetProperty("priorHash", out var prior) || pinned != File.Exists(baseline) ||
                    prior.GetString() != (pinned ? Hash(Read(baseline, ScriptLimit)) : null) ||
                    row.GetProperty("script").GetString() != Hash(Read(Path.Combine(path, Original), ScriptLimit)) ||
                    row.GetProperty("recording").GetString() != Hash(Read(Path.Combine(path, Archive))))
                    throw new InvalidDataException("The retained expectations, original inputs or baseline changed.");
            }
            return Run(Path.Combine(path, Original), Path.Combine(path, Archive), output,
                File.Exists(baseline) ? baseline : null);
        }

        internal static string Run(string scriptPath, string archivePath, string? output = null, string? prior = null)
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
            string? expected = null, expectedHistory = null;
            int assertions = 0;
            try
            {
                string script = Text(raw);
                assertions = ScenarioScript.Assertions(script);
                phase = "source";
                var source = OpenArchive(bytes, true, folder);
                if (accepted != null)
                {
                    phase = "pinned inputs";
                    using var doc = ScenarioScript.Document(Text(accepted));
                    var root = doc.RootElement;
                    CheckFormat(root);
                    expected = root.GetProperty("final").GetString();
                    expectedHistory = root.GetProperty("history").GetString();
                    if (string.IsNullOrEmpty(expectedHistory) ||
                        root.GetProperty("script").GetString() != Hash(raw) ||
                        root.GetProperty("recording").GetString() != Hash(bytes) ||
                        root.GetProperty("assertions").GetInt32() != assertions ||
                        string.IsNullOrEmpty(expected))
                        throw new InvalidDataException("The original recording, assertions or baseline changed.");
                }
                phase = "assertions";
                history = ScenarioScript.Run(script, source, game => current = game);
                phase = "branch replay";
                byte[] data = history.Encode();
                Save(Path.Combine(folder, "history.rcm"), data);
                var read = RecordedMatch.Read(data);
                read.Verify();
                // Compare the existing end condition in addition to scripted
                // expectations. A passing subset must not hide drift elsewhere.
                if (expected != null && expected != read.FinalFingerprint)
                    throw new InvalidDataException($"Tick {read.EndTick}. Expected {expected}, actual {read.FinalFingerprint}.");
                // Equal final state can still hide a removed in-tick checkpoint
                // or a duplicated command. Pin the complete verified branch.
                string historyHash = Hash(data);
                if (expectedHistory != null && expectedHistory != historyHash)
                    throw new InvalidDataException($"Branch history changed. Expected {expectedHistory}, actual {historyHash}.");
                phase = "baseline";
                Write(folder, Baseline, new {
                    format = Format, script = Hash(raw), recording = Hash(bytes), assertions, history = historyHash,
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
                Write(folder, "review.json", new { format = Format, phase, assertions, expected, actual = error.Message, replay, prior = accepted != null, priorHash = accepted == null ? null : Hash(accepted),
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
