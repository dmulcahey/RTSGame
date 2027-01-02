#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Crossing;
using static Crossing.ScenarioFiles;
using static DrillScenarios;

// Drill is a different authority from Duel. Rebuild its short exercises from
// the starting rules and ordered inputs, using the very same Accept/Step path.
// Tick alone cannot identify a position across Pause, Advance or Replay.
internal sealed class DrillCase
{
    private const int Format = 1;
    private const int Limit = 4 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true, IgnoreReadOnlyProperties = true, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record Input(Command Kind, int X, int Z, int[] Squads, bool Accepted);
    internal sealed record Placement(int Id, int X, int Z, int PreviousX, int PreviousZ)
    {
        internal void Apply(Drill game)
        {
            if ((uint)Id >= game.Units.Length) throw new InvalidDataException("Invalid staged walker.");
            ref Walker w = ref game.Units[Id];
            (w.X, w.Z, w.PreviousX, w.PreviousZ) = (X, Z, PreviousX, PreviousZ);
        }
    }

    private sealed record Mark(int Generation, int Tick, ulong Digest, Input? Order, Placement? Staged);
    private sealed record History(int Version, int Revision, uint Protocol, int Rate, int FingerprintEvery,
        string Case, bool StdioReference, Rules Initial, List<Mark> Marks);
    private readonly Dictionary<Drill, History> histories = new();
    private readonly string name, reproduce;
    private readonly bool stdio;
    private readonly int interval = HostRecordings.FingerprintEvery;
    private Drill? focus;
    private object? interrupted;
    internal Func<object>? Transport;

    private DrillCase(string title, bool host)
    {
        name = title;
        stdio = host;
        reproduce = "Tools/scenario.sh suite " + (host ? "DRILL" : "DRILL_MANAGED");
    }

    internal static void Check(string name, Action<DrillCase> test, bool host = false)
    {
        var run = new DrillCase(name, host);
        var recordings = new List<object>();
        Scenario.Run(name, () =>
        {
            try
            {
                using (Scenario.TimedDrillGameplay("drill-case/" + Key(name)))
                    test(run);
                Require(run.histories.Count > 0, "Missing Drill recording");
                foreach (var (game, history) in run.histories)
                {
                    run.MarkState(game);
                    byte[] data = Encode(history);
                    var stored = Decode(data);
                    var replayed = Replay(stored, out int verified);
                    Store(data);
                    recordings.Add(Observe(stored, data, verified, game, replayed));
                }
                Console.WriteLine($"RECORDED {name} {run.histories.Count} verified, " +
                    $"{run.histories.Values.Count(h => h.Marks.Any(m => m.Staged != null))} staged");
            }
            catch (Exception e)
            {
                try { run.Preserve(e); }
                catch (Exception storage) { Console.Error.WriteLine("Could not retain complete Drill evidence. " + storage.Message); }
                throw;
            }
        }, run.reproduce);
        // Publish only after the original check returned and each history
        // replayed from its stored bytes. Like drill-recovery, this goes to the
        // owning family or direct managed suite, including stdio CheckLink families.
        Scenario.ObserveOutcome("drill-case/" + Key(name), new { Recordings = recordings });
    }

    // Observation names are machine keys. Each recording keeps the actual
    // title in Case, and the scenario parser enforces name shape and uniqueness.
    internal static string Key(string title) => Regex.Replace(title, "[^A-Za-z0-9_./-]", "-");

    // Facts come from the decoded stored history and its replay, never from the
    // case's own assertions. Ticks are natural values, not timing claims.
    // North is the stored starting passage. Speed and spacing are the rules in
    // effect at the verified end, after any accepted Admin orders.
    private static object Observe(History stored, byte[] data, int verified, Drill live, Drill replayed) => new
    {
        stored.Case, Fingerprint = Convert.ToHexString(data.AsSpan(^32)), Operations = verified,
        North = ((Passage)stored.Initial.north).ToString(), Speed = replayed.Rules.speed,
        Spacing = replayed.Rules.spacing,
        Marks = stored.Marks.Count, Orders = stored.Marks.Count(m => m.Order?.Accepted == true),
        Refused = stored.Marks.Count(m => m.Order?.Accepted == false),
        Staged = stored.Marks.Count(m => m.Staged != null),
        live.Generation, live.Tick, Digest = live.Digest(),
        ReplayGeneration = replayed.Generation, ReplayTick = replayed.Tick, ReplayDigest = replayed.Digest()
    };

    internal Drill Open(Rules rules)
    {
        var game = new Drill(rules);
        histories.Add(game, new History(Format, RecordedMatch.GameRevision, LinkProtocol.Version, Drill.Hz,
            interval, name, stdio, rules.Copy(), new List<Mark>()));
        MarkState(game);
        return game;
    }

    private void MarkState(Drill game, Input? order = null, Placement? staged = null)
    {
        focus = game;
        var marks = histories[game].Marks;
        var mark = new Mark(game.Generation, game.Tick, game.Digest(), order, staged);
        if (order == null && staged == null && marks.Count != 0 &&
            marks[^1].Generation == mark.Generation && marks[^1].Tick == mark.Tick && marks[^1].Digest == mark.Digest) return;
        marks.Add(mark);
    }

    internal void Stage(Drill game, Placement edit)
    {
        MarkState(game);
        interrupted = edit;
        edit.Apply(game);
        MarkState(game, staged:edit);
        interrupted = null;
    }

    internal bool Accept(Drill game, Order order)
    {
        MarkState(game);
        interrupted = new { order.Kind, order.X, order.Z, order.Squads };
        int tick = game.Tick, generation = game.Generation, rows = game.Units.Length;
        bool accepted = game.Accept(order);
        Scenario.TimingDrillOrder(game, order.Kind, accepted, tick, generation, rows);
        MarkState(game, new Input(order.Kind, order.X, order.Z, (int[])order.Squads.Clone(), accepted));
        interrupted = null;
        return accepted;
    }

    internal void Issue(Drill game, Command kind, int x = 0, int z = 0, params int[] squads) =>
        Require(Accept(game, new Order(kind, x, z, squads)), $"Rejected {kind} at tick {game.Tick}");

    internal void Step(Drill game)
    {
        focus = game;
        interrupted = "Step";
        int tick = game.Tick, generation = game.Generation, rows = game.Units.Length;
        game.Step();
        Scenario.TimingDrillStep(game, tick, generation, rows);
        if (game.Tick % interval == 0) MarkState(game);
        interrupted = null;
    }

    internal static TimeoutException Timeout(string expected, object actual)
    {
        var error = new TimeoutException($"Expected {expected}. Actual {Json(actual)}");
        error.Data["Expected"] = expected;
        return error;
    }

    internal void Until(Drill game, Func<bool> done, string expected, int budget = 1800)
    {
        focus = game;
        while (!done())
        {
            if (budget-- <= 0 || game.Paused)
                throw Timeout(expected, State(game));
            Step(game);
        }
    }

    internal Drill Copy(Drill game)
    {
        using var timing = Scenario.TimingVerification();
        MarkState(game);
        return Replay(Decode(Encode(histories[game])), out _);
    }

    private static byte[] Encode(History history)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(history, Options);
        return body.Concat(MatchRecording.Fingerprint(body)).ToArray();
    }

    private static History Decode(byte[] data)
    {
        if (data.Length <= 32 || data.Length > Limit) throw new InvalidDataException("Invalid Drill length.");
        byte[] body = data[..^32];
        if (!data.AsSpan(^32).SequenceEqual(MatchRecording.Fingerprint(body)))
            throw new InvalidDataException("Corrupt Drill history.");
        var h = JsonSerializer.Deserialize<History>(body, Options);
        if (h == null || h.Version != Format || h.Revision != RecordedMatch.GameRevision ||
            h.Protocol != LinkProtocol.Version || h.Rate != Drill.Hz)
            throw new InvalidDataException("Incompatible Drill recording.");
        if (h.FingerprintEvery <= 0 || string.IsNullOrEmpty(h.Case) || h.Initial?.Valid != true ||
            h.Marks == null || h.Marks.Count == 0)
            throw new InvalidDataException("Incomplete Drill recording.");
        return h;
    }

    private static Drill Replay(History h, out int verified)
    {
        verified = 0;
        var game = new Drill(h.Initial);
        // Bound work even for a malformed recording with a very large tick.
        long remaining = 100_000_000;
        foreach (var mark in h.Marks)
        {
            if (mark == null || (mark.Order != null && mark.Staged != null) ||
                (verified == 0 && (mark.Order != null || mark.Staged != null || mark.Tick != 0)))
                throw new InvalidDataException("Invalid Drill operation.");
            int steps = mark.Order == null && mark.Staged == null ? mark.Tick - game.Tick : 0;
            if (mark.Tick < 0 || steps < 0 || (steps > 0 && game.Paused) ||
                (remaining -= (1L + steps) * game.Units.Length) < 0)
                throw new InvalidDataException("Invalid Drill step span or work limit exceeded.");
            if (mark.Order is Input input)
            {
                if (!Enum.IsDefined(input.Kind) || input.Squads == null ||
                    game.Accept(new Order(input.Kind, input.X, input.Z, input.Squads)) != input.Accepted)
                    throw new InvalidDataException($"Drill acknowledgment diverged at operation {verified}.");
            }
            else if (mark.Staged is Placement edit) edit.Apply(game);
            else for (int i = 0; i < steps; i++) game.Step();
            if (mark.Generation != game.Generation || mark.Tick != game.Tick || mark.Digest != game.Digest())
                throw new InvalidDataException($"Drill divergence at operation {verified}. Expected " +
                    $"{mark.Generation}/{mark.Tick}/{mark.Digest:X16}, actual {game.Generation}/{game.Tick}/{game.Digest():X16}.");
            verified++;
        }
        return game;
    }

    internal static void Verify(string file)
    {
        var history = Decode(Read(file, Limit));
        var game = Replay(history, out int verified);
        Console.Write(Json(new { history.Case, history.Version, history.Revision, history.StdioReference,
            history.FingerprintEvery, verified, staged = history.Marks.Any(m => m.Staged != null), final = State(game) }));
    }

    private static void Store(byte[] bytes)
    {
        string home = Home;
        var root = DirectoryFor(Path.Combine(home, "drill"));
        var folder = HostRecordings.PrivateDirectory(Path.Combine(root, "completed"));
        const string prefix = "exercise-";
        Save(Path.Combine(folder.FullName, prefix + Guid.NewGuid().ToString("N") + ".drill"), bytes);
        if (Scenario.OwnsRecordingRoot(home)) return;
        foreach (var old in folder.GetFiles(prefix + "*.drill")
            .Where(f => (f.Attributes & FileAttributes.ReparsePoint) == 0 &&
                Guid.TryParseExact(Path.GetFileNameWithoutExtension(f.Name).Substring(prefix.Length), "N", out _))
            .OrderByDescending(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.Ordinal).Skip(HostRecordings.Keep))
            old.Delete();
    }

    internal static object State(Drill game) => new {
        game.Generation, game.Tick, game.Paused, game.Moving, game.Holding, game.Waiting, game.Inside,
        game.Caught, game.Rerouted, game.Lost, game.Rescued, game.WarningCount, game.SecuredAt,
        digest = game.Digest().ToString("X16")
    };

    private void Preserve(Exception error)
    {
        string root = NewFolder("failed");
        error.Data["ScenarioFolder"] = root;
        Console.Error.WriteLine($"Retained {name} in {root}\n{reproduce}");
        Write(root, "case.json", new { name, reproduce, matches = histories.Count });
        if (histories.Count == 0)
            Write(root, "failure.json", new { name, reproduce, actual = error.Message, reason = error.GetType().Name });
        int i = 0;
        foreach (var (game, history) in histories.OrderByDescending(pair => pair.Key == focus).ToArray())
        {
            string dir = i == 0 ? root : DirectoryFor(Path.Combine(root, "related-" + i));
            i++;
            MarkState(game);
            int verified = 0;
            try { Replay(history, out verified); }
            catch (Exception divergence)
            {
                Save(Path.Combine(dir, "attempt.drill"), Encode(history));
                Write(dir, "divergence.json", new { divergence.Message, verified });
            }
            string path = Path.Combine(dir, "history.drill");
            if (verified > 0)
                Save(path, Encode(history with { Marks = history.Marks.Take(verified).ToList() }));
            Write(dir, "failure.json", new { name, failingTick = game.Tick, game.Generation,
                expected = error.Data["Expected"], actual = error.Message, reason = error.GetType().Name,
                reproduce, replay = verified == 0 ? null : "Tools/scenario.sh verify " + Quote(path), verified });
            Write(dir, "recent.json", new { live = State(game), transport = Transport?.Invoke(),
                pending = i == 1 ? interrupted : null, operations = history.Marks.TakeLast(24) });
        }
    }
}
