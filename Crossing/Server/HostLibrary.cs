#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;

namespace Crossing
{
    // Only the parent process owns these redirected handles. No Peer can
    // supply a folder, load a recording, select a branch or request a save.
    internal sealed class HostLibrary : IDisposable
    {
        internal readonly MatchLibrary Library;
        internal readonly Duel? Restored;
        internal readonly RecordedMatch? ContinueFrom;
        internal readonly Side West;
        private readonly BinaryReader input;
        private Task<(long Through, string Title, PlanRow[] Draft)?>? request;
        private Task? writing;

        internal static HostLibrary? Open(Arena map, bool solo)
        {
            if (Environment.GetEnvironmentVariable(DuelSession.LibraryPipe) != "1") return null;
            if (map != Arena.Ridge || !Console.IsInputRedirected || !Console.IsOutputRedirected)
                throw new InvalidDataException();
            try { return new HostLibrary(solo); }
            catch (Exception e) when (HostRecordings.OptionalCaptureError(e))
            {
                // Do not echo local filenames or data from an unreadable file.
                throw new InvalidDataException("Could not open this match.");
            }
        }

        private HostLibrary(bool solo)
        {
            input = new BinaryReader(Console.OpenStandardInput());
            if (input.ReadInt32() != DuelSession.LibraryPipeVersion) throw new InvalidDataException();
            Library = new MatchLibrary(input.ReadString());
            West = (Side)input.ReadByte();
            string id = input.ReadString();
            int tick = input.ReadInt32(), applied = input.ReadInt32();
            if (tick < -1 || applied < -1 || (applied >= 0 && tick < 0) || (tick >= 0 && id.Length == 0))
                throw new InvalidDataException();
            if (id.Length != 0)
            {
                if (!solo) throw new InvalidDataException();
                // Read rejects staged matches and unfinished multiplayer
                // recordings, and checks summary metadata against the body.
                var source = Library.Read(id);
                if (tick >= 0) Restored = source.Practice(tick, applied);
                else
                {
                    Restored = source.Fork(source.EndTick);
                    ContinueFrom = source;
                }
                if (Restored.West != West || !Restored.Solo || Restored.Map != Arena.Ridge ||
                    Restored.Tick == 0 || !Restored.BothReady || Restored.Winner != -1)
                    throw new InvalidDataException();
            }
            if (solo) request = Task.Run(Next);
        }

        private (long Through, string Title, PlanRow[] Draft)? Next()
        {
            try { return (input.ReadInt64(), input.ReadString(), PlanRow.Read(input)); }
            catch (IOException) { return null; }
        }

        private static void Reply(string result)
        {
            try
            {
                Console.WriteLine(result);
                Console.Out.Flush();
            }
            catch (IOException) { } // The parent already closed its pipe.
        }

        internal void Poll(Duel game, long received)
        {
            if (request == null || !request.IsCompleted || writing is { IsCompleted: false }) return;
            var next = request.GetAwaiter().GetResult();
            if (next == null) { request = null; return; }
            var (through, title, draft) = next.Value;
            if (through > received) return;
            request = Task.Run(Next);
            if (!game.Solo || !game.BothReady || game.Tick == 0 || game.Winner != -1 || game.Recording == null)
            {
                Reply("ERROR");
                return;
            }
            // Only this simulation thread may freeze the state. Compression
            // and disk I/O use the immutable snapshot away from the clock.
            RecordedMatch frozen;
            try { frozen = game.Recording.Capture(); }
            catch (Exception e) when (HostRecordings.OptionalCaptureError(e)) { Reply("ERROR"); return; }
            writing = Task.Run(() =>
            {
                try { Library.Store(title, frozen, draft); Reply("SAVED"); }
                catch (ArgumentException) { Reply("TITLE"); }
                catch (Exception e) when (HostRecordings.OptionalCaptureError(e)) { Reply("ERROR"); }
            });
        }

        public void Dispose()
        {
            // The next pipe read can remain blocked until this host exits.
            // Only an admitted write needs draining.
            writing?.GetAwaiter().GetResult();
        }
    }
}
