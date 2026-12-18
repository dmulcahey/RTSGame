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
            if (args.Length is 5 or 6 or 7 && (args[0] == "--duel" || args[0] == "--bot"))
                return DuelHost.Run(args);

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
                    while (orders.TryAdd(LinkProtocol.ReadOrder(input))) { }
                    exitCode = 4; // Backlog limit reached. Never silently drop commands.
                }
                catch (EndOfStreamException) { } // Parent closed stdin or exited.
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
