#nullable enable
using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace Crossing
{
    /// <summary>
    /// One server per local session. Call Submit and Pump on the main thread.
    /// Only Pump changes the client drill. Neither method waits on pipe I/O.
    /// </summary>
    public sealed class LocalLink : IDisposable
    {
        private readonly BlockingCollection<byte[]> requests = new BlockingCollection<byte[]>(LinkProtocol.QueueSize);
        private readonly BlockingCollection<Message> replies = new BlockingCollection<Message>(LinkProtocol.QueueSize);
        private readonly Stopwatch idle = Stopwatch.StartNew();
        private readonly Process? child;
        private readonly Thread? sender;
        private readonly Thread? receiver;
        private int closed;
        private string? error;

        public int ServerPid { get; }
        public int Accepted { get; private set; }
        public int Rejected { get; private set; }
        public event Action<Order>? OrderAccepted;
        public int Verified { get; private set; }
        public int LastVerifiedTick { get; private set; } = -1;
        public string? Error => Volatile.Read(ref error);
        public bool Ready => Verified > 0 && Running;
        private bool Running => Volatile.Read(ref closed) == 0 && Error == null;

        public LocalLink(string executablePath, Drill drill)
        {
            if (drill.Tick != 0)
                throw new ArgumentException("Start the local server with a fresh drill.", nameof(drill));

            // Snapshot the settings here so the I/O threads never access live simulation data.
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            writer.Write(LinkProtocol.Version);
            drill.Rules.Write(writer);
            writer.Flush();
            byte[] hello = buffer.ToArray();

            try
            {
                child = Process.Start(new ProcessStartInfo
                {
                    FileName = Path.GetFullPath(executablePath),
                    Arguments = "--stdio",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true
                }) ?? throw new InvalidOperationException("Server did not start.");
                ServerPid = child.Id;
                StreamWriter input = child.StandardInput;
                StreamReader output = child.StandardOutput;
                sender = new Thread(() => Send(input, hello)) { IsBackground = true, Name = "Send orders" };
                receiver = new Thread(() => Receive(output)) { IsBackground = true, Name = "Receive simulation" };
                sender.Start();
                receiver.Start();
            }
            catch (Exception failure) when (failure is IOException or Win32Exception or InvalidOperationException
                                            or NotSupportedException or UnauthorizedAccessException)
            {
                Fail("Could not start the local server. " + failure.Message);
                Dispose();
            }
        }

        public bool Submit(Order order)
        {
            if (!Running)
                return false;
            // Reject unencodable requests locally. The server validates every wire order.
            if (order.Squads == null || order.Squads.Length > Drill.MaxExercise / Drill.SquadSize)
            {
                Rejected++;
                return false;
            }
            try
            {
                if (requests.TryAdd(LinkProtocol.Encode(order))) return true;
                Fail("Too many pending orders. Restart the local session.");
            }
            catch (InvalidOperationException) when (!Running) { } // Concurrent pipe closure.
            return false;
        }

        public void Pump(Drill drill)
        {
            if (!Running)
                return;

            // Limit catch-up work per rendered frame while preserving every server event.
            for (int i = 0; i < 32 && replies.TryTake(out Message message); i++)
            {
                idle.Restart();
                if (!Ready && message.Kind != Reply.Checkpoint)
                {
                    Fail("Missing local server handshake.");
                    return;
                }
                switch (message.Kind)
                {
                    case Reply.Checkpoint:
                        if (drill.Tick != message.Tick || drill.Digest() != message.Digest)
                        {
                            Fail("Simulation mismatch. Restart the local session.");
                            return;
                        }
                        Verified++;
                        LastVerifiedTick = message.Tick;
                        break;
                    case Reply.Advance:
                        if (drill.Paused)
                        {
                            Fail("Unexpected server step while paused.");
                            return;
                        }
                        drill.Step();
                        break;
                    case Reply.Accepted:
                        if (!drill.Accept(message.Command))
                        {
                            Fail("Order mismatch. Restart the local session.");
                            return;
                        }
                        Accepted++;
                        OrderAccepted?.Invoke(message.Command);
                        break;
                    case Reply.Rejected:
                        Rejected++;
                        break;
                }
            }
            if (idle.ElapsedMilliseconds > 10000)
                Fail("Local server timed out.");
        }

        private readonly struct Message
        {
            public readonly Reply Kind;
            public readonly Order Command;
            public readonly int Tick;
            public readonly ulong Digest;

            public Message(BinaryReader reader)
            {
                Kind = (Reply)reader.ReadByte();
                Command = default;
                Tick = 0;
                Digest = 0;
                switch (Kind)
                {
                    case Reply.Accepted:
                        Command = LinkProtocol.ReadOrder(reader);
                        break;
                    case Reply.Checkpoint:
                        Tick = reader.ReadInt32();
                        Digest = reader.ReadUInt64();
                        break;
                    case Reply.Advance:
                    case Reply.Rejected:
                        break;
                    default:
                        throw new InvalidDataException("Unknown server reply.");
                }
            }
        }

        private void Send(StreamWriter input, byte[] hello)
        {
            try
            {
                using var pipe = input;
                using var writer = new BinaryWriter(pipe.BaseStream, Encoding.UTF8, true);
                writer.Write(hello);
                writer.Flush();
                foreach (byte[] request in requests.GetConsumingEnumerable())
                {
                    if (!Running) break;
                    LinkProtocol.WriteOrder(writer, request);
                    writer.Flush();
                }
            }
            catch (Exception failure) when (failure is IOException or ObjectDisposedException)
            {
                Fail("Order pipe closed.");
            }
        }

        private void Receive(StreamReader output)
        {
            try
            {
                using var pipe = output;
                using var reader = new BinaryReader(pipe.BaseStream, Encoding.UTF8, true);
                LinkProtocol.CheckVersion(reader);
                while (Running)
                {
                    if (!replies.TryAdd(new Message(reader)))
                        Fail("Local server backlog exceeded. Restart the session.");
                }
            }
            catch (Exception failure) when (failure is IOException or InvalidDataException or ObjectDisposedException
                                            or ArgumentException or OverflowException or FormatException)
            {
                Fail("Local server disconnected or sent an invalid reply.");
            }
        }

        private void Fail(string reason)
        {
            if (Volatile.Read(ref closed) == 0 && Interlocked.CompareExchange(ref error, reason, null) == null)
                requests.CompleteAdding();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0)
                return;
            requests.CompleteAdding(); // Writer closes stdin. EOF tells the child to exit.
            if (child != null)
            {
                try
                {
                    if (!child.WaitForExit(350))
                    {
                        child.Kill();
                        if (!child.WaitForExit(500))
                            error = "Local server did not exit in time.";
                    }
                }
                catch (InvalidOperationException) { } // Already exited.
                catch (Win32Exception failure)
                {
                    error = "Could not stop the local server. " + failure.Message;
                }
                child.Dispose();
            }
            if ((sender?.Join(100) ?? true) && (receiver?.Join(100) ?? true))
            {
                requests.Dispose();
                replies.Dispose();
            }
        }
    }
}
