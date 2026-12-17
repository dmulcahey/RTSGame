#nullable enable
using System;
using System.IO;
using Crossing;

internal static class FilmChecks
{
    internal static void Run()
    {
        static void Require(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }

        foreach (string flag in new[] { "-batchmode", "-dedicated", "-crossing-click-check",
            "-crossing-audio", "-crossing-review", "-crossing-water", "-crossing-river-profile",
            "-crossing-scale", "-order-proof", "-skip-film" })
            Require(FilmTrack.Bypass(new[] { "The Crossing", flag }), $"Film intercepted {flag}");
        Require(!FilmTrack.Bypass(new[] { "The Crossing", "-screen-fullscreen", "0", "-logFile", "player.log" }),
            "Ordinary interactive launch suppressed the film");

        const string fixture = "WEBVTT\n\nF27\n00:00:01.000 --> 00:00:02.000\nA\nFirst line\nNext line" +
            "\n\nF28\n00:00:02.000 --> 00:00:03.000\nB\nSecond" +
            "\n\nF29\n00:00:04.000 --> 00:00:05.000\nC\nThird";
        var sample = FilmTrack.Read("\uFEFF" + fixture.Replace("\n", "\r\n"));
        Require(sample.Length == 3 && sample[0].Dialogue == "First line\nNext line" &&
            sample[0].AboveBallot && sample[1].AboveBallot && !sample[2].AboveBallot &&
            FilmTrack.At(sample, 1) == sample[0] && FilmTrack.At(sample, 2)?.Speaker == "B" &&
            FilmTrack.At(sample, 3) == null && FilmTrack.At(sample, 5) == null, "Caption fixture failed");

        const string block = "\n\nID\n00:00:03.000 --> 00:00:04.000\nSpeaker\nDialogue";
        try
        {
            FilmTrack.Read("WEBVTT" + block + block);
            throw new InvalidOperationException("Overlapping subtitles were accepted");
        }
        catch (InvalidDataException) { }
        Console.WriteLine("PASS opening bypass and caption parser");

        if (!File.Exists("Assets/StreamingAssets/Film/dialogue.vtt")) return;
        string text = File.ReadAllText("Assets/StreamingAssets/Film/dialogue.vtt");
        var cues = FilmTrack.Read("\uFEFF" + text.Replace("\r\n", "\n").Replace("\n", "\r\n"));
        Require(cues.Length == 40, "Incomplete opening captions");
        foreach (var cue in cues)
        {
            Require(FilmTrack.At(cues, cue.Start) == cue && FilmTrack.At(cues, cue.End - 1.0 / 24) == cue &&
                FilmTrack.At(cues, cue.End) != cue, $"Boundary error at {cue.Start}");
        }
        for (int i = 0; i < cues.Length; i++)
            Require(cues[i].AboveBallot == (i == 26 || i == 27), $"Caption obscures vote at cue {i+1}");
        Require(FilmTrack.At(cues, 80)?.Speaker == "Custodian lift" &&
            FilmTrack.At(cues, 130)?.Speaker == "Bellwater child", "A scene cut truncated a line");
        Require(FilmTrack.At(cues, 143.5)?.Speaker == "Far Shore child" &&
            FilmTrack.At(cues, 145.25) == null && FilmTrack.At(cues, 0) == null &&
            FilmTrack.At(cues, 2)?.Speaker == "Bellwater child", "Final silence or replay captions changed");

        Console.WriteLine("PASS opening film bypasses, named cues, timing and replay");
    }
}
