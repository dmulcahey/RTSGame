#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Crossing;

internal static class FilmChecks
{
    internal static void Run()
    {
        var bypassed = new List<bool>();
        foreach (string flag in new[] { "-batchmode", "-dedicated", "-crossing-click-check",
            "-crossing-audio", "-crossing-review", "-crossing-water", "-crossing-river-profile",
            "-crossing-scale", "-order-proof", "-skip-film" })
        {
            bool bypass = FilmTrack.Bypass(new[] { "The Crossing", flag });
            Require(bypass, $"Film intercepted {flag}");
            bypassed.Add(bypass);
        }
        bool interactive = FilmTrack.Bypass(new[] { "The Crossing", "-screen-fullscreen", "0", "-logFile", "player.log" });
        Require(!interactive, "Ordinary interactive launch suppressed the film");

        const string fixture = "WEBVTT\n\nF27\n00:00:01.000 --> 00:00:02.000\nA\nFirst line\nNext line" +
            "\n\nF28\n00:00:02.000 --> 00:00:03.000\nB\nSecond" +
            "\n\nF29\n00:00:04.000 --> 00:00:05.000\nC\nThird";
        var sample = ReadCaptions(fixture);
        Require(sample.Length == 3 && sample[0].Dialogue == "First line\nNext line" &&
            sample[0].AboveBallot && sample[1].AboveBallot && !sample[2].AboveBallot &&
            FilmTrack.At(sample, 1) == sample[0] && FilmTrack.At(sample, 2)?.Speaker == "B" &&
            FilmTrack.At(sample, 3) == null && FilmTrack.At(sample, 5) == null, "Caption fixture failed");

        const string block = "\n\nID\n00:00:03.000 --> 00:00:04.000\nSpeaker\nDialogue";
        Reject<InvalidDataException>(() => FilmTrack.Read("WEBVTT" + block + block), "Out of order caption 2");
        Reject<InvalidDataException>(() => FilmTrack.Read("WEBVTT"), "No WEBVTT cues");

        string schedule = SyntheticSchedule();
        var cues = ReadCaptions(schedule);
        CheckSyntheticSchedule(cues);
        Reject<InvalidOperationException>(() => CheckSyntheticSchedule(sample), "Expected 40 captions");
        Reject<InvalidOperationException>(() => CheckSyntheticSchedule(
            ReadCaptions(schedule.Replace("\nF27\n", "\nOther27\n", StringComparison.Ordinal))),
            "Caption obscures vote at cue 27");
        Reject<InvalidOperationException>(() => CheckSyntheticSchedule(ReadCaptions(schedule.Replace(
            "00:02:08.000 --> 00:02:12.000", "00:02:08.000 --> 00:02:10.000", StringComparison.Ordinal))),
            "Synthetic caption cut was truncated");

        Scenario.ObserveOutcome("synthetic-caption-layout", new
        {
            Bypassed = bypassed, InteractiveBypass = interactive, SampleCount = sample.Length,
            Dialogue = sample[0].Dialogue,
            AboveBallot = new[] { sample[0].AboveBallot, sample[1].AboveBallot, sample[2].AboveBallot },
            CaptionCount = cues.Length,
            Speakers = new[] { FilmTrack.At(cues, 83.75)?.Speaker, FilmTrack.At(cues, 84)?.Speaker,
                FilmTrack.At(cues, 131.75)?.Speaker, FilmTrack.At(cues, 132)?.Speaker,
                FilmTrack.At(cues, 162.5)?.Speaker, FilmTrack.At(cues, 163)?.Speaker, FilmTrack.At(cues, 0)?.Speaker,
                FilmTrack.At(cues, 4)?.Speaker }
        });
        Console.WriteLine("PASS opening bypass and synthetic caption timing, placement and replay");
    }

    // The separately authorized check supplies historical contents from verified private inputs.
    internal static void RunHistoricalCaptionQualification(string text)
    {
        var cues = ReadCaptions(text);
        CheckBoundariesAndPlacement(cues);
        Require(FilmTrack.At(cues, 80)?.Speaker == "Custodian lift" &&
            FilmTrack.At(cues, 130)?.Speaker == "Bellwater child", "A scene cut truncated a line");
        Require(FilmTrack.At(cues, 143.5)?.Speaker == "Far Shore child" &&
            FilmTrack.At(cues, 145.25) == null && FilmTrack.At(cues, 0) == null &&
            FilmTrack.At(cues, 2)?.Speaker == "Bellwater child", "Final silence or replay captions changed");

        Console.WriteLine("PASS historical opening caption timing and replay");
    }

    private static FilmTrack.Cue[] ReadCaptions(string text) =>
        FilmTrack.Read("\uFEFF" + text.Replace("\r\n", "\n").Replace("\n", "\r\n"));

    // Independent development fixture. Cue 20 and cue 32 meet their successors at an exact cut.
    private static string SyntheticSchedule()
    {
        static string Timestamp(int seconds) =>
            TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);

        var text = new StringBuilder("WEBVTT");
        for (int cue = 1; cue <= 40; cue++)
        {
            int start = 4 * cue;
            int end = start + (cue is 20 or 32 ? 4 : 3);
            text.Append(FormattableString.Invariant($"\n\nF{cue:00}\n{Timestamp(start)} --> {Timestamp(end)}\nSpeaker {cue:00}\nSynthetic caption."));
        }
        return text.ToString();
    }

    private static void CheckSyntheticSchedule(FilmTrack.Cue[] cues)
    {
        CheckBoundariesAndPlacement(cues);
        Require(FilmTrack.At(cues, 83.75)?.Speaker == "Speaker 20" &&
            FilmTrack.At(cues, 84)?.Speaker == "Speaker 21" &&
            FilmTrack.At(cues, 131.75)?.Speaker == "Speaker 32" &&
            FilmTrack.At(cues, 132)?.Speaker == "Speaker 33", "Synthetic caption cut was truncated");
        Require(FilmTrack.At(cues, 162.5)?.Speaker == "Speaker 40" && FilmTrack.At(cues, 163) == null &&
            FilmTrack.At(cues, 0) == null && FilmTrack.At(cues, 4)?.Speaker == "Speaker 01",
            "Synthetic caption silence or replay changed");
    }

    private static void CheckBoundariesAndPlacement(FilmTrack.Cue[] cues)
    {
        Require(cues.Length == 40, "Expected 40 captions");
        for (int i = 0; i < cues.Length; i++)
        {
            var cue = cues[i];
            Require(FilmTrack.At(cues, cue.Start) == cue && FilmTrack.At(cues, cue.End - 1.0 / 24) == cue &&
                FilmTrack.At(cues, cue.End) != cue, $"Boundary error at cue {i + 1}");
            Require(cue.AboveBallot == (i == 26 || i == 27), $"Caption obscures vote at cue {i + 1}");
        }
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Reject<T>(Action action, string expectedError) where T : Exception
    {
        try { action(); }
        catch (T error) when (error.Message == expectedError) { return; }
        throw new InvalidOperationException($"Caption check did not reject: {expectedError}");
    }
}
