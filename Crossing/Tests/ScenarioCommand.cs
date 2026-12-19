#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using static Crossing.ScenarioFiles;

namespace Crossing
{
    internal static class ScenarioCommand
    {
        private const string Usage = @"Tools/scenario.sh verify MATCH
                  replay MATCH [--at T] [--applied N]
                  fork MATCH --at T --output FILE [--applied N] [--ticks N] [--ai recorded|none|west|east|both]
                  run CASE MATCH [--output ROOT]
                  migrate CASE MATCH [--baseline PRIOR] [--output ROOT]
                  regress BUNDLE [--output ROOT]
                  list
                  suite NAME
                  record --output FILE [--seed N] [--ticks N] [--starts N]
An operation position is the absolute number of inputs already applied. Omit it to include the entire tick.
All artifacts are private. Exports require new files. Successful migrations and failures get separate folders.";

        private sealed class Arguments
        {
            private readonly Queue<string> words;
            private readonly Dictionary<string,string> flags = new();
            internal Arguments(string[] args)
            {
                words = new Queue<string>();
                for (int i = 0; i < args.Length; i++)
                {
                    string term = args[i];
                    if (!term.StartsWith("--", StringComparison.Ordinal)) { words.Enqueue(term); continue; }
                    if (++i >= args.Length || !flags.TryAdd(term, args[i])) throw new ArgumentException("Missing or repeated " + term);
                }
            }
            internal string Word() => words.Count != 0 ? words.Dequeue() : throw new ArgumentException(Usage);
            internal string? Flag(string key) => flags.Remove("--" + key, out var result) ? result : null;
            internal int Number(string key, int fallback, int max = int.MaxValue)
            {
                string? input = Flag(key);
                if (input == null) return fallback;
                if (!int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n > max)
                    throw new ArgumentException("Invalid --" + key);
                return n;
            }
            internal void End()
            {
                if (flags.Count != 0 || words.Count != 0) throw new ArgumentException("Unexpected options.\n" + Usage);
            }
        }

        internal static int Run(string[] args)
        {
            try
            {
                if (args.Length == 0 || args[0] is "help" or "--help") { Console.WriteLine(Usage); return 0; }
                var a = new Arguments(args);
                string command = a.Word();
                switch (command)
                {
                    case "list":
                        a.End();
                        foreach (var item in Checks.Suites) Console.WriteLine(item.Key);
                        break;
                    case "suite":
                    {
                        string key = a.Word();
                        a.End();
                        Checks.Suite(key);
                        break;
                    }
                    case "record":
                    {
                        string destination = Output(a);
                        int seed = a.Number("seed", 68231);
                        int starts = a.Number("starts", 0, RidgeMap.StartsPerBank * RidgeMap.StartsPerBank - 1);
                        int ticks = a.Number("ticks", 300, 1_000_000);
                        a.End();
                        var watch = new RidgeWatch(Side.Custodians, RidgeConfig.Default, RidgeMap.Generate(seed), starts);
                        var game = watch.WatchFixture;
                        using var recording = game.Record(HostRecordings.SnapshotEvery, HostRecordings.FingerprintEvery);
                        for (int i = 0; i < ticks && game.Winner < 0; ++i) game.WatchTick();
                        Export(destination, recording.Capture());
                        break;
                    }
                    case "regress":
                    {
                        string folder = a.Word();
                        string? root = a.Flag("output");
                        a.End();
                        ScenarioCase.Recheck(folder, root);
                        break;
                    }
                    case "run":
                    case "migrate":
                    {
                        string script = a.Word(), source = a.Word();
                        string? output = a.Flag("output");
                        string? baseline = command == "migrate" ? a.Flag("baseline") : null;
                        a.End();
                        ScenarioCase.Run(script, source, output, baseline);
                        break;
                    }
                    case "verify":
                    case "replay":
                    case "fork":
                    {
                        string file = a.Word();
                        if (command == "verify" && file.EndsWith(".drill", StringComparison.OrdinalIgnoreCase))
                        {
                            a.End();
                            DrillScenarios.Verify(file);
                            break;
                        }
                        var source = RecordedMatch.Read(Read(file));
                        if (command == "verify")
                        {
                            a.End();
                            source.Verify();
                            Console.Write(Json(Summary(source)));
                            break;
                        }
                        int tick = a.Number("at", command == "fork" ? -1 : source.EndTick);
                        int applied = a.Number("applied", -1);
                        if (tick < 0) throw new ArgumentException("Select a fork tick with --at.");
                        if (command == "replay")
                        {
                            a.End();
                            var cursor = source.Open(tick, applied);
                            Console.Write(Json(new { cursor.Tick, cursor.Applied, cursor.RestoredTick,
                                fingerprint = Hash(cursor.Game.SaveState()), original = Summary(source),
                                observations = Recent(source, cursor.Game, cursor.Applied) }));
                            break;
                        }
                        string destination = Output(a);
                        string policy = a.Flag("ai") ?? "recorded";
                        int ticks = a.Number("ticks", 0, 1_000_000);
                        a.End();
                        Export(destination, Branch(source, tick, applied, ticks, policy));
                        break;
                    }
                    default: throw new ArgumentException(Usage);
                }
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Scenario failed. " + e.Message);
                return 2;
            }
        }

        private static string Output(Arguments args) => args.Flag("output") ?? throw new ArgumentException("Supply a new --output file.");

        private static void Export(string path, RecordedMatch match)
        {
            byte[] bytes = match.Encode();
            var check = RecordedMatch.Read(bytes);
            check.Verify();
            Save(path, bytes);
            Console.Write(Json(Summary(check)));
        }

        internal static RecordedMatch Branch(RecordedMatch source, int tick, int applied, int ticks, string policy)
        {
            if (policy == "recorded")
                return source.Window(tick, checked(tick + ticks), applied, ticks == 0 ? applied : -1);
            if (policy is not ("none" or "west" or "east" or "both")) throw new ArgumentException("Unknown --ai policy.");
            var game = source.Fork(tick, applied);
            using var recording = game.Record(source.SnapshotEvery, source.FingerprintEvery);
            for (int i = 0; i < ticks; i++)
            {
                int before = game.Tick;
                if (policy == "both" && game.Map == Arena.Ridge) game.WatchTick();
                else
                {
                    if (policy is "west" or "both") game.Think(0);
                    if (policy is "east" or "both") game.Think(1);
                    game.Step();
                }
                if (game.Tick == before) throw new InvalidOperationException($"Clock held at {before}. Check pause, readiness or the result.");
            }
            return recording.Capture();
        }
    }
}
