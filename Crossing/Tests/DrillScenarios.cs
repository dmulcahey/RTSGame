#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using Crossing;

internal static class DrillScenarios
{
    internal static void Run() => Checks.RunFamilies("DRILL");
    internal static void Verify(string file) => DrillCase.Verify(file);

    internal static void Require(bool pass, string reason)
    {
        if (pass) return;
        var error = new InvalidOperationException(reason);
        error.Data["Expected"] = reason;
        throw error;
    }

    internal static IEnumerable<Checks.Family> Families()
    {
        yield return new(nameof(Managed), Managed);
        foreach (Passage north in Enum.GetValues<Passage>())
            yield return new($"{nameof(CheckLink)}.{north}", () =>
            {
                var rules = LoadRules();
                DrillCase.Check($"CheckLink {north}", run => CheckLink(run, rules, north), host:true);
            });
    }

    private static Rules LoadRules()
    {
        Rules rules = JsonSerializer.Deserialize<Rules>(File.ReadAllText("Assets/StreamingAssets/field-rules.json"),
            new JsonSerializerOptions { IncludeFields = true }) ?? throw new InvalidDataException();
        Require(rules.Valid, "Editable defaults must be valid.");
        return rules;
    }

    internal static void Managed()
    {
        RouteChecks.Run();
        Rules rules = LoadRules();
        DrillRuleChecks.Run(rules);
        CorridorChecks.Run(rules);
        FormationChecks.Run(rules);
        DrillCase.Check("Rescue", run =>
        {
            var drill = run.Open(rules);
            run.Issue(drill, Command.Replay);
            for (int i = 0; i < 1500; i++) run.Step(drill);
            Require(drill.KnownDown && drill.Caught > 0 && drill.Rerouted > 0, "No witnessed recovery");
            Require(drill.Complete && drill.Holding == 0, "Beacon and convoy did not both reach safety");
            Console.WriteLine($"PASS rescue: {drill.BeaconInside} sheltered, {drill.Rescued} reserves across, {drill.Caught} caught, {drill.Rerouted} rerouted");
            var copy = run.Copy(drill);
            Require(copy.Digest() == drill.Digest(), "Replay changed the final state");
            Console.WriteLine("PASS replay determinism");
        });
    }

    private static void CheckLink(DrillCase run, Rules template, Passage north)
    {
        var rules = template.Copy();
        rules.north = (int)north;
        rules.sight = 1000;
        var replica = new Drill(rules);
        var offline = run.Open(rules);
        using var link = new LocalLink(Path.GetFullPath("Builds/Host/CrossingServer"), replica);
        run.Transport = () => new { link.Accepted, link.Rejected, link.Verified, link.LastVerifiedTick,
            link.Error, replica = DrillCase.State(replica) };
        int acknowledgments = 0;
        var outstanding = new Queue<(Order Command, ulong Digest)>();
        link.OrderAccepted += order =>
        {
            acknowledgments++;
            Require(acknowledgments == link.Accepted, "An accepted order must be acknowledged exactly once");
            // The first pause establishes the host's autonomous tick. Every
            // subsequent acknowledgment must match the recorded offline input
            // and state at that exact operation, including the replay reset.
            if (acknowledgments == 1) Require(order.Kind == Command.Pause, "Initial order changed");
            else
            {
                Require(outstanding.TryDequeue(out var pending), "Unexpected order acknowledgment");
                var (expected, digest) = pending;
                Require(order.Kind == expected.Kind && order.X == expected.X && order.Z == expected.Z &&
                    order.Squads.AsSpan().SequenceEqual(expected.Squads), "Server changed command order");
                Require(replica.Digest() == digest, $"Replica diverged on acknowledgment {acknowledgments}");
            }
            if (order.Kind == Command.Move)
                Require(replica.Squads[order.Squads[0]].X == order.X, "Move acknowledged before replica applied it");
        };

        void WaitUntil(Func<bool> done, string expected)
        {
            var timer = Stopwatch.StartNew();
            while (!done())
            {
                link.Pump(replica);
                if (link.Error != null) throw new IOException(link.Error);
                if (timer.ElapsedMilliseconds > 5000)
                    throw DrillCase.Timeout(expected, run.Transport());
                Thread.Sleep(1);
            }
        }

        WaitUntil(() => link.Ready && replica.Tick > 0, "server clock");
        Require(link.Submit(new Order(Command.Pause)), "Pause could not be sent");
        Require(acknowledgments == 0, "Local submission cannot acknowledge a server order");
        WaitUntil(() => replica.Paused && link.LastVerifiedTick == replica.Tick, "pause checkpoint");
        run.Until(offline, () => offline.Tick == replica.Tick, "replica clock");
        run.Issue(offline, Command.Pause);
        Require(replica.Digest() == offline.Digest(), "Initial server clock mismatch");
        int responses = link.Accepted;
        int proofs = link.Verified;
        void Send(Order command)
        {
            Require(run.Accept(offline, command), "Offline rejected " + command.Kind);
            outstanding.Enqueue((command, offline.Digest()));
            Require(link.Submit(command), "Failed to submit " + command.Kind);
            responses++;
            proofs++;
        }
        void Verify()
        {
            WaitUntil(() => link.Accepted == responses && link.Verified == proofs, $"{responses} acknowledgments, {proofs} proofs");
            Require(acknowledgments == responses, "Wrong server acknowledgment count");
            Require(replica.Digest() == offline.Digest(), $"Server disagrees with offline at {offline.Tick}");
        }
        void Reject(Order command)
        {
            Require(!run.Accept(offline, command), "Offline accepted invalid " + command.Kind);
            Require(link.Submit(command), "Failed to submit invalid " + command.Kind);
        }
        Reject(new Order(Command.Move, 0, 0, 0));
        Reject(new Order(Command.Move, int.MinValue, 0, 0));
        Reject(new Order(Command.Stop, 0, 0, 42));
        Reject(new Order(Command.Spacing, DrillSetting.Spacing.Min-1));
        WaitUntil(() => link.Rejected == 4, "four rejections");
        Require(acknowledgments == 1, "Rejected server order produced a successful acknowledgment");
        Send(DrillSetting.Speed.Adjust(rules.speed, true));
        Send(new Order(Command.Speed, rules.speed));
        Verify();
        Send(new Order(Command.Collapse));
        Verify();
        Require(!replica.KnownDown && replica.WarningCount == 0, "Hidden state leaked to observer");
        Send(new Order(Command.Garrison, 0, 0, 0));
        Send(new Order(Command.Dispatch));
        for (int block = 0; block < 12; block++)
        {
            for (int i = 0; i < 40; i++) Send(new Order(Command.Advance));
            Verify();
            if (block == 3)
            {
                Require(replica.KnownDown, "Contact failed to reveal bridge");
                Require(north == Passage.Safe ? replica.Holding == 0 : replica.Holding > 0,
                    "Incorrect rerouting decision");
                Send(new Order(Command.Move, -39000, 4000, 1));
                Send(new Order(Command.North, (int)Passage.Safe));
                Send(new Order(Command.Speed, 9800));
            }
        }
        Require(replica.BeaconInside == 12 && replica.Units[12].X < -Drill.Bank, "Superseding order lost");
        Send(new Order(Command.Replay));
        WaitUntil(() => replica.Generation == 2 && link.Verified >= proofs, "replay checkpoint");
        Require(outstanding.Count == 0 && acknowledgments == responses, "Replay acknowledgment missing");
        Console.WriteLine($"PASS server {north}: {link.Verified} verified checkpoints, {link.Rejected} invalid orders rejected");
        link.Dispose();
        link.Dispose();
        try
        {
            using Process server = Process.GetProcessById(link.ServerPid);
            Require(server.HasExited, "Server still running after disposal");
        }
        catch (ArgumentException) { }
    }
}
