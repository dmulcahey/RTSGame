#nullable enable
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Crossing
{
    internal static class Program
    {
        private static readonly long TickDuration = Stopwatch.Frequency / Drill.Hz;

        private static int Main(string[] args)
        {
            if (args.Length is 5 or 6 or 7 or 8 && (args[0] == "--duel" || args[0] == "--bot"))
                return DuelHost.Run(args);

            if (args.Length == 1 && args[0] == "--verify-history")
            {
                if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
                try
                {
                    using var input = new BinaryReader(Console.OpenStandardInput());
                    return VerifyHistory(input);
                }
                catch (Exception error) when (IsPipeError(error)) { return 3; }
            }

            if (args.Length is 2 or 3 && args[0] == "--verify-chain")
            {
                bool recover = args.Length == 3 && args[2] == "--recover";
                if (!Console.IsOutputRedirected || !Path.IsPathFullyQualified(args[1]) ||
                    args.Length == 3 && !recover)
                    return 2;
                try
                {
                    using var source = MatchChain.OpenPrefix(args[1]);
                    var proof = MatchChain.Open(source, RidgeScale.Default, recover: recover);
                    string status = proof.Complete ? "COMPLETE" : "INCOMPLETE";
                    Console.WriteLine(FormattableString.Invariant(
                        $"{status} {proof.EndTick} {proof.EndApplied} {proof.Segments} {RecordedMatch.Hex(proof.Seal)}"));
                    return proof.Complete ? 0 : 4;
                }
                catch (Exception error) when (HostRecordings.OptionalCaptureError(error) || error is FormatException)
                { return 3; }
            }

            if (args.Length != 1 || args[0] != "--stdio" ||
                !Console.IsInputRedirected || !Console.IsOutputRedirected)
                return 2;

            try
            {
                using var input = new BinaryReader(Console.OpenStandardInput());
                using var output = new BinaryWriter(Console.OpenStandardOutput());
                LinkProtocol.CheckVersion(input);
                var drill = new Drill(Rules.Read(input));
                output.Write(LinkProtocol.Version);
                Checkpoint(output, drill);
                return Run(input, output, drill);
            }
            catch (Exception error) when (IsPipeError(error))
            {
                return 3;
            }
        }

        // Local, read-only verification. No lobby, player import, library or
        // peer accepts staged recordings. Every checkpoint is verified from
        // the opening before any digest leaves the private output pipe.
        private static int VerifyHistory(BinaryReader input)
        {
            int size=input.ReadInt32();
            if (size<=0 || size>RecordedMatch.FileLimit) return 3;
            var payload=input.ReadBytes(size);
            if (payload.Length!=size || input.BaseStream.ReadByte()!=-1) return 3;
            var match=RecordedMatch.Read(payload);
            var cursor=new MatchCursor(match);
            cursor.Advance(match.EndTick,match.InputCount);
            var end=cursor.VerifiedGame;
            if (Environment.GetEnvironmentVariable("CROSSING_CANDIDATE_TRACE")=="1")
            {
                // Snapshot before projecting the endpoint. A diagnostic read
                // must never be credited to the simulation's spatial work.
                Console.Error.WriteLine(end.CandidateKernel);
                Console.Error.WriteLine(end.CandidateKernel.BatchTrace());
                Console.Error.WriteLine(end.CandidateKernel.WindowTrace());
            }
            using var receipt=new MemoryStream();
            using (var writer=new BinaryWriter(receipt,System.Text.Encoding.UTF8,true))
            {
                writer.Write(MatchRecording.Fingerprint(payload));
                writer.Write(cursor.Tick);
                writer.Write(cursor.Applied);
                writer.Write(MatchRecording.Fingerprint(end));
                writer.Write(end.SeatCount);
                using var packet=new MemoryStream();
                using var wire=new BinaryWriter(packet);
                for(int seat=0;seat<end.SeatCount;seat++)
                {
                    packet.SetLength(0);
                    DuelWire.WriteView(wire,end.View(seat));
                    wire.Flush();
                    writer.Write(System.Security.Cryptography.SHA256.HashData(
                        packet.GetBuffer().AsSpan(0,checked((int)packet.Length))));
                }
            }
            receipt.Position=0;
            using var output=Console.OpenStandardOutput();
            receipt.CopyTo(output);
            return 0;
        }

        private static bool IsPipeError(Exception error) =>
            error is IOException or InvalidDataException or ArgumentException or OverflowException or FormatException;

        private static void Checkpoint(BinaryWriter output, Drill drill)
        {
            output.Write((byte)Reply.Checkpoint);
            output.Write(drill.Tick);
            output.Write(drill.Digest());
            output.Flush();
        }

        private static int Run(BinaryReader input, BinaryWriter output, Drill drill)
        {
            var orders = new BlockingCollection<Order>(LinkProtocol.QueueSize);
            int exitCode = 0;

            // Only the simulation thread mutates the drill or writes the reply stream.
            void Receive()
            {
                try
                {
                    while (LinkProtocol.TryReadOrder(input, out var order))
                        if (!orders.TryAdd(order))
                        {
                            exitCode = 4; // Backlog limit reached. Never silently drop commands.
                            return;
                        }
                }
                catch (Exception error) when (IsPipeError(error))
                {
                    exitCode = 3;
                }
                finally
                {
                    orders.CompleteAdding();
                }
            }

            new Thread(Receive) { IsBackground = true, Name = "Order intake" }.Start();
            var clock = Stopwatch.StartNew();
            long nextTick = TickDuration;
            long nextCheck = Stopwatch.Frequency;
            while (!orders.IsAddingCompleted)
            {
                long now = clock.ElapsedTicks;
                if (now >= nextCheck)
                {
                    Checkpoint(output, drill);
                    nextCheck = clock.ElapsedTicks + Stopwatch.Frequency;
                    continue;
                }

                if (!drill.Paused && now >= nextTick)
                {
                    drill.Step();
                    output.Write((byte)Reply.Advance);
                    output.Flush();
                    // Bound catch-up after suspension without dropping any simulation steps.
                    nextTick = Math.Max(nextTick + TickDuration, now - 2 * TickDuration);
                    now = clock.ElapsedTicks;
                }

                // A late tick must still service queued commands, including pause.
                long deadline = drill.Paused ? nextCheck : Math.Min(nextCheck, nextTick);
                int wait = deadline <= now ? 0 : (int)Math.Ceiling((deadline - now) * 1000.0 / Stopwatch.Frequency);
                if (!orders.TryTake(out Order order, wait))
                    continue;

                bool wasPaused = drill.Paused;
                int oldTick = drill.Tick;
                if (!drill.Accept(order))
                {
                    output.Write((byte)Reply.Rejected);
                    output.Flush();
                    continue;
                }
                output.Write((byte)Reply.Accepted);
                LinkProtocol.WriteOrder(output, LinkProtocol.Encode(order));
                output.Flush();
                if (wasPaused || drill.Paused || oldTick != drill.Tick)
                {
                    Checkpoint(output, drill);
                    nextCheck = clock.ElapsedTicks + Stopwatch.Frequency;
                    nextTick = clock.ElapsedTicks + TickDuration;
                }
            }
            return exitCode;
        }
    }
}
