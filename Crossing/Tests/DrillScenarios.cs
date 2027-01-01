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
        yield return new(nameof(CheckPipeBoundary), () => CheckPipeBoundary(LoadRules()));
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
        object? recovery = null;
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
            recovery = new
            {
                drill.Tick, drill.KnownDown, drill.Caught, drill.Rerouted, drill.Complete,
                drill.Holding, drill.BeaconInside, drill.Rescued, Digest = drill.Digest(),
                ReplayTick = copy.Tick, ReplayDigest = copy.Digest()
            };
        });
        // Publish from the owning family or direct managed suite after the recorded check returns.
        Scenario.ObserveOutcome("drill-recovery", recovery!);
    }

    private static void CheckPipeBoundary(Rules rules)
    {
        const uint version = 0x31475243; // CRG1
        ulong initialDigest = new Drill(rules).Digest();

        void Check(string name, uint hello, Rules? settings, byte[] tail, int expectedExit)
        {
            var start = new ProcessStartInfo(Path.GetFullPath("Builds/Host/CrossingServer"))
            {
                UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--stdio" },
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            using var child = Process.Start(start) ?? throw new IOException("Missing native drill worker.");
            try
            {
                var error = child.StandardError.ReadToEndAsync();
                using var result = new MemoryStream();
                var output = child.StandardOutput.BaseStream.CopyToAsync(result);
                using (var input = new BinaryWriter(child.StandardInput.BaseStream))
                {
                    input.Write(hello);
                    settings?.Write(input);
                    input.Write(tail);
                }
                Require(child.WaitForExit(5000), $"{name}: native drill worker did not exit.");
                output.GetAwaiter().GetResult();
                string details = error.GetAwaiter().GetResult();
                Require(child.ExitCode == expectedExit, $"{name}: exit {child.ExitCode}, expected {expectedExit}. {details}");
                if (settings == null)
                {
                    Require(result.Length == 0, $"{name}: helper replied before a valid opening.");
                    Scenario.ObserveOutcome(name, new { child.ExitCode, HasReply = result.Length != 0 });
                    return;
                }

                result.Position = 0;
                using var reply = new BinaryReader(result);
                uint protocol = reply.ReadUInt32();
                byte kind = reply.ReadByte();
                int tick = reply.ReadInt32();
                ulong digest = reply.ReadUInt64();
                Require(protocol == version && kind == (byte)Reply.Checkpoint &&
                    tick == 0 && digest == initialDigest, $"{name}: opening checkpoint changed.");
                var followups = new SortedSet<string>(StringComparer.Ordinal);
                while (result.Position < result.Length)
                {
                    var next = (Reply)reply.ReadByte();
                    followups.Add(next.ToString());
                    if (next == Reply.Advance) continue;
                    Require(next == Reply.Checkpoint, $"{name}: an incomplete order produced a decision.");
                    _ = reply.ReadInt32();
                    _ = reply.ReadUInt64();
                }
                Scenario.ObserveOutcome(name, new
                {
                    child.ExitCode, Protocol = protocol, Reply = ((Reply)kind).ToString(),
                    Tick = tick, Digest = digest, InitialDigest = initialDigest, FollowupReplies = followups
                });
            }
            finally
            {
                if (!child.HasExited)
                {
                    child.Kill();
                    child.WaitForExit(2000);
                }
            }
        }

        Check("previous-hello", 0x30475243, null, Array.Empty<byte>(), 3);
        Check("missing-rules", version, null, Array.Empty<byte>(), 3);
        Check("truncated-frame-length", version, rules, new byte[] { 13 }, 3);
        Check("truncated-frame-body", version, rules, new byte[] { 13, 0, 0, 0, 7 }, 3);
        Check("truncated-encoded-order", version, rules, new byte[] { 1, 0, 0, 0, 7 }, 3);
        Check("fresh-clean-eof", version, rules, Array.Empty<byte>(), 0);
        Console.WriteLine("PASS native drill refused incomplete input and recreated the original opening.");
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
        int replayTick = -1;
        ulong replayDigest = 0;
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
            if (order.Kind == Command.Replay)
            {
                replayTick = replica.Tick;
                replayDigest = replica.Digest();
            }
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
        Scenario.ObserveOutcome("drill-link-pause", new
        {
            link.Ready, replica.Paused, replica.Tick, link.LastVerifiedTick, link.Accepted,
            Acknowledgments = acknowledgments, ReplicaDigest = replica.Digest(), OfflineDigest = offline.Digest()
        });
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
        Scenario.ObserveOutcome("drill-link-refusals", new
        {
            link.Rejected, link.Accepted, Acknowledgments = acknowledgments
        });
        Send(DrillSetting.Speed.Adjust(rules.speed, true));
        Send(new Order(Command.Speed, rules.speed));
        Verify();
        Send(new Order(Command.Collapse));
        Verify();
        Require(!replica.KnownDown && replica.WarningCount == 0, "Hidden state leaked to observer");
        Scenario.ObserveOutcome("drill-link-hidden", new { replica.KnownDown, replica.WarningCount });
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
                Scenario.ObserveOutcome("drill-link-contact", new
                {
                    Passage = replica.North.ToString(), replica.KnownDown, replica.Holding
                });
                Send(new Order(Command.Move, -39000, 4000, 1));
                Send(new Order(Command.North, (int)Passage.Safe));
                Send(new Order(Command.Speed, 9800));
            }
        }
        Require(replica.BeaconInside == 12 && replica.Units[12].X < -Drill.Bank, "Superseding order lost");
        Scenario.ObserveOutcome("drill-link-supersession", new
        {
            replica.BeaconInside, UnitX = replica.Units[12].X
        });
        Send(new Order(Command.Replay));
        WaitUntil(() => replica.Generation == 2 && link.Verified >= proofs, "replay checkpoint");
        Require(outstanding.Count == 0 && acknowledgments == responses, "Replay acknowledgment missing");
        Scenario.ObserveOutcome("drill-link-replay", new
        {
            replica.Generation, link.Accepted, link.Verified, link.Rejected, Outstanding = outstanding.Count,
            Acknowledgments = acknowledgments, ReplayTick = replayTick, OfflineTick = offline.Tick,
            ReplayDigest = replayDigest, OfflineDigest = offline.Digest()
        });
        Console.WriteLine($"PASS server {north}: {link.Verified} verified checkpoints, {link.Rejected} invalid orders rejected");
        link.Dispose();
        link.Dispose();
        bool exited;
        try
        {
            using Process server = Process.GetProcessById(link.ServerPid);
            exited = server.HasExited;
            Require(exited, "Server still running after disposal");
        }
        catch (ArgumentException) { exited = true; }
        Scenario.ObserveOutcome("drill-link-exit", new { Exited = exited, link.Ready });
    }
}
