#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Crossing
{
    internal static class FilmTrack
    {
        // Leave every capture, measurement, host and pointer fixture on the
        // original CommandPost startup path. No file access or preferences.
        internal static bool Bypass(string[] arguments)
        {
            foreach (string arg in arguments)
                if (arg.StartsWith("-crossing-", StringComparison.OrdinalIgnoreCase) ||
                    arg.StartsWith("-river-", StringComparison.OrdinalIgnoreCase) ||
                    arg.StartsWith("-bay-", StringComparison.OrdinalIgnoreCase) ||
                    arg is "-batchmode" or "-nographics" or "-dedicated" or "-server" or
                        "-order-proof" or "-clean" or "-capture-sdr" or "-identity-check" or
                        "-light-check" or "-runTests" or "-skip-film")
                    return true;
            return false;
        }

        internal sealed class Cue
        {
            internal readonly double Start, End;
            internal readonly bool AboveBallot;
            internal readonly string Speaker, Dialogue;

            internal Cue(string id, double start, double end, string speaker, string dialogue)
            {
                AboveBallot = id is "F27" or "F28";
                Start = start;
                End = end;
                Speaker = speaker;
                Dialogue = dialogue;
            }
        }

        // The supplied VTT has cue ID, interval, speaker and 1–2 spoken lines.
        // Preserve the names and line breaks. Reject partial or overlapping cues.
        internal static Cue[] Read(string text)
        {
            static double Seconds(string value) =>
                TimeSpan.ParseExact(value, @"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture).TotalSeconds;

            string[] blocks = text.TrimStart('\uFEFF').Replace("\r\n", "\n").TrimEnd()
                .Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (blocks.Length < 2 || blocks[0] != "WEBVTT") throw new InvalidDataException("No WEBVTT cues");
            var result = new List<Cue>(blocks.Length - 1);
            double previousEnd = 0;
            for (int i = 1; i < blocks.Length; i++)
            {
                string[] lines = blocks[i].Split('\n');
                if (lines.Length < 4 || lines.Length > 5 || string.IsNullOrWhiteSpace(lines[2]))
                    throw new InvalidDataException($"Invalid caption {i}");
                string[] interval = lines[1].Split(new[] { " --> " }, StringSplitOptions.None);
                if (interval.Length != 2) throw new InvalidDataException($"Invalid caption time {i}");
                double start = Seconds(interval[0]), end = Seconds(interval[1]);
                if (start < previousEnd || end <= start) throw new InvalidDataException($"Out of order caption {i}");
                result.Add(new Cue(lines[0], start, end, lines[2], string.Join("\n", lines, 3, lines.Length - 3)));
                previousEnd = end;
            }
            return result.ToArray();
        }

        internal static Cue? At(Cue[] cues, double mediaTime)
        {
            foreach (Cue cue in cues)
            {
                if (mediaTime < cue.Start) break;
                if (mediaTime < cue.End) return cue;
            }
            return null;
        }
    }
}
