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
        private readonly TextWriter replies, notices;
        private Task<(long Through, string? Title, PlanRow[] Draft, int Tick, int Revision)?>? request;
        private Task? writing;
        private (string Title, RecordedMatch Frozen)? completed;
        private MatchRecording? capture;
        private bool warned, stopped;

        internal void Observe(MatchRecording recording) => capture = recording;

        // Stderr belongs only to the local helper's parent. Keep save replies
        // on stdout and all status, timing and storage data off peer links.
        internal void Warn(string code)
        {
            try { notices.WriteLine(code); }
            catch (IOException) { }
        }

        private void Pressure()
        {
            if (capture == null || stopped) return;
            if (capture.Error != null) { stopped = true; Warn(DuelSession.RecordingStopped); }
            else if (!warned && capture.NearLimit) { warned = true; Warn(DuelSession.RecordingLow); }
        }

        internal static HostLibrary? Open(Arena map, bool solo)
        {
            if (Environment.GetEnvironmentVariable(DuelSession.LibraryPipe) != "1") return null;
            if (map != Arena.Ridge || !Console.IsInputRedirected || !Console.IsOutputRedirected)
                throw new InvalidDataException();
            try { return new HostLibrary(solo, new BinaryReader(Console.OpenStandardInput()), Console.Out, Console.Error); }
            catch (Exception e) when (HostRecordings.OptionalCaptureError(e))
            {
                // Do not echo local filenames or data from an unreadable file.
                throw new InvalidDataException("Could not open this match.");
            }
        }

        internal HostLibrary(bool solo, BinaryReader input, TextWriter replies, TextWriter notices,
            Func<string,long?>? freeSpace = null)
        {
            this.input = input;
            this.replies = replies;
            this.notices = notices;
            if (input.ReadInt32() != DuelSession.LibraryPipeVersion) throw new InvalidDataException();
            Library = new MatchLibrary(input.ReadString(), RidgeScale.Default, freeSpace ?? MatchLibrary.Available);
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

        private (long Through, string? Title, PlanRow[] Draft, int Tick, int Revision)? Next()
        {
            try
            {
                byte kind = input.ReadByte();
                long through = input.ReadInt64();
                if (through < 0) throw new InvalidDataException();
                return kind switch
                {
                    DuelSession.SaveRequest => (through, input.ReadString(), PlanRow.Read(input), -1, -1),
                    DuelSession.IssueRequest => (through, null, Array.Empty<PlanRow>(), input.ReadInt32(), input.ReadInt32()),
                    _ => throw new InvalidDataException()
                };
            }
            catch (IOException) { return null; }
            catch (InvalidDataException) { Reply("ERROR"); return null; }
        }

        private void Reply(string result)
        {
            try
            {
                replies.WriteLine(result);
                replies.Flush();
            }
            catch (IOException) { } // The parent already closed its pipe.
        }

        internal void Poll(Duel game, long received)
        {
            Pressure();
            if (request == null || !request.IsCompleted || writing is { IsCompleted: false }) return;
            var next = request.GetAwaiter().GetResult();
            if (next == null) { request = null; return; }
            var (through, title, draft, tick, revision) = next.Value;
            if (through > received) return;
            request = Task.Run(Next);
            if (!game.Solo || !game.BothReady || game.Tick == 0 || game.Winner != -1 ||
                title == null && (!game.Paused || game.StepPending || through != received ||
                    game.Tick != tick || game.ConfigRevision != revision || game.Recording == null))
            {
                Reply("ERROR");
                return;
            }
            // Only this simulation thread may freeze the state. Compression
            // and disk I/O use the immutable snapshot away from the clock.
            RecordedMatch frozen;
            bool positionOnly = game.Recording == null;
            try { frozen = Freeze(game); }
            catch (Exception e) when (HostRecordings.OptionalCaptureError(e)) { Reply("ERROR"); return; }
            writing = Task.Run(() =>
            {
                try
                {
                    if (title == null) Reply(Library.StageIssue(frozen));
                    else { Library.Store(title, frozen, draft); Reply(positionOnly ? "POSITION" : "SAVED"); }
                }
                catch (MatchLibrary.InsufficientSpace) { Reply("SPACE"); }
                catch (ArgumentException) { Reply("TITLE"); }
                catch (Exception e) when (HostRecordings.OptionalCaptureError(e)) { Reply("ERROR"); }
            });
        }

        internal static RecordedMatch Freeze(Duel game)
        {
            if (game.Recording != null) return game.Recording.Capture();
            // After exhaustion a manual solo save can still preserve the
            // exact current position. Do not splice in an unrecorded gap.
            if (!game.Solo || !game.BothReady || game.Tick == 0 || game.Winner != -1)
                throw new InvalidOperationException("A position save requires an active solo game.");
            using var current = game.Record();
            return current.Capture();
        }

        // The recorder seals before the final peer report. The owning
        // session outlives Play, so a slow or unavailable player library
        // cannot hold that report. Reuse the same immutable capture.
        internal void AfterResult(string title, RecordedMatch frozen) => completed = (title, frozen);

        public void Dispose()
        {
            // The next pipe read can remain blocked until this host exits.
            // Drain the admitted manual write before committing the replay.
            writing?.GetAwaiter().GetResult();
            if (completed == null) return;
            var (title, frozen) = completed.Value;
            completed = null;
            try { Library.Store(title, frozen); }
            catch (Exception e) when (HostRecordings.OptionalCaptureError(e)) { Warn(DuelSession.ReplayUnavailable); }
        }
    }
}
