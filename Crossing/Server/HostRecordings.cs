#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Crossing
{
    // Opt in on the authority's machine only. Neither the target directory
    // nor a session token, address or other connection data belongs in a match.
    internal sealed class HostRecordings : IDisposable
    {
        private readonly string? directory;
        private readonly HostLibrary? owner;
        private readonly Duel game;
        private readonly MatchRecording recording;
        private readonly Func<string,long?> freeSpace;
        private bool closed;
        private Task<bool>? pending;

        private static int Read(string key, int fallback, int maximum = int.MaxValue) =>
            int.TryParse(Environment.GetEnvironmentVariable("CROSSING_RECORD_" + key),
                NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value > 0 && value <= maximum
                ? value : fallback;

        internal static int SnapshotEvery => Read("SNAPSHOT", MatchRecording.DefaultSnapshotEvery);
        internal static int FingerprintEvery => Read("FINGERPRINT", MatchRecording.DefaultFingerprintEvery);
        internal static int Keep => Read("KEEP", 16, 1000);

        internal HostRecordings(string? target, Duel source, HostLibrary? owner,Func<string,long?>? freeSpace=null)
        {
            directory = target;
            this.freeSpace=freeSpace??MatchLibrary.Available;
            game = source;
            this.owner = owner;
            recording = owner?.ContinueFrom != null ? game.Continue(owner.ContinueFrom) :
                game.Record(SnapshotEvery, FingerprintEvery, watch:true);
            owner?.Observe(recording);
        }

        private static void CaptureStatus(string code)
        {
            if (Environment.GetEnvironmentVariable(DuelSession.LibraryPipe) != "1") return;
            try { Console.Error.WriteLine(code); }
            catch (IOException) { }
        }

        internal static HostRecordings? Start(Duel game, HostLibrary? owner = null, Func<string,long?>? freeSpace = null)
        {
            string? root = Environment.GetEnvironmentVariable(DuelSession.DeveloperRecordingDirectory);
            string? directory = null;
            if (!string.IsNullOrEmpty(root))
            {
                try { directory = PrivateDirectory(root).FullName; }
                catch (Exception e) when (OptionalCaptureError(e))
                {
                    CaptureStatus(DuelSession.CaptureUnavailable);
                    Console.Error.WriteLine("Private development capture unavailable.");
                }
            }
            if (directory == null && owner == null) return null;
            try { return new HostRecordings(directory, game, owner, freeSpace); }
            catch (Exception e) when (OptionalCaptureError(e) && owner?.Restored == null)
            {
                owner?.Warn(DuelSession.RecordingStopped);
                if (directory != null) CaptureStatus(DuelSession.CaptureUnavailable);
                Console.Error.WriteLine("Private match capture unavailable. Continuing without recording.");
                return null;
            }
        }

        internal static bool OptionalCaptureError(Exception e) =>
            e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
                or InvalidOperationException or OverflowException or NotSupportedException or System.Security.SecurityException;

        private const UnixFileMode Owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        internal static DirectoryInfo PrivateDirectory(string directory)
        {
            if (!Path.IsPathFullyQualified(directory))
                throw new ArgumentException("Capture requires an absolute private directory.");
            var folder = OperatingSystem.IsWindows() ? Directory.CreateDirectory(directory)
                : Directory.CreateDirectory(directory, Owner | UnixFileMode.UserExecute);
            if ((folder.Attributes & FileAttributes.ReparsePoint) != 0 || (!OperatingSystem.IsWindows() &&
                (folder.UnixFileMode & ~(Owner | UnixFileMode.UserExecute)) != 0))
                throw new UnauthorizedAccessException("Choose a private capture directory.");
            return folder;
        }

        // Write once, adjacent to the destination. A reader must never
        // mistake a short write for a complete recording.
        internal static void WriteNew(string path, byte[] content) =>
            MatchLibrary.WriteNew(path, content.Length, MatchLibrary.Available(Path.GetDirectoryName(path)!),
                writer => writer.Write(content));

        internal static string Store(string directory, RecordedMatch match, bool failed,Func<string,long?>? freeSpace=null) =>
            Persist(directory, match, failed, !failed, freeSpace);

#if CROSSING_CHECKS
        // A test worker's private case owns these controls through verification.
        internal static string StoreRequired(string directory, RecordedMatch match) =>
            Persist(directory, match, failed: false, rotate: false, freeSpace: null);
#endif

        private static string Persist(string directory, RecordedMatch match, bool failed, bool rotate, Func<string,long?>? freeSpace)
        {
            var root = PrivateDirectory(directory);
            var folder = PrivateDirectory(Path.Combine(root.FullName, failed ? "failed" : "completed"));
            const string prefix = "host-";
            string path = Path.Combine(folder.FullName, prefix + Guid.NewGuid().ToString("N") + ".rcm");
            using(var data=match.Compress())
                MatchLibrary.WriteNew(path,data.Length,(freeSpace??MatchLibrary.Available)(folder.FullName),data.Drain);
            // Only completed host captures take part in rotation. Never
            // replace an older file, follow a link or prune failures.
            if (rotate)
            {
                foreach (var old in folder.GetFiles(prefix + "*.rcm")
                    .Where(f => (f.Attributes & FileAttributes.ReparsePoint) == 0 &&
                        Guid.TryParseExact(Path.GetFileNameWithoutExtension(f.Name).Substring(prefix.Length), "N", out _))
                    .OrderByDescending(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.Ordinal).Skip(Keep))
                    old.Delete();
            }
            return path;
        }

        private void Finish()
        {
            if (game.Winner != -1 && recording.Error == null)
            {
                MatchTimeline? match;
                try { match = recording.Freeze(); }
                catch (Exception e) when (OptionalCaptureError(e)) { match = null; }
                if (match != null)
                {
                    // Both destinations share the complete capture. The
                    // first consumer expands the retained inputs off-clock.
                    var frozen=new Lazy<RecordedMatch>(() => match.Export());
                    if (owner != null && game.AllActiveSeatsReady && game.Tick > 0 && !AbandonedSolo(match))
                    {
                        string mode = !game.Solo ? "Two players" : match.StartTick > 0 ? "Practice" : "Solo";
                        string result = game.Winner == RidgeOutcome.Draw ? "Draw" : game.Winner == 0 ? "West won" : "East won";
                        owner.AfterResult($"{mode} · Ridge {game.BoardCode} · {result}", frozen);
                    }
                    if (directory != null) pending=Write(directory,frozen,null,freeSpace);
                    return;
                }
            }
            // Recover the completed prefix only. A writer failure can
            // interrupt a later operation on the same simulation tick.
            if (game.Winner != -1) owner?.Warn(DuelSession.ReplayUnavailable);
            if (directory == null) return;
            var prefix=recording.LastValidPrefix();
            pending=Write(directory,new Lazy<RecordedMatch>(() => prefix.Export()),
                $"Interrupted at tick {game.Tick}, input {recording.InputCount}. " +
                $"Replay through tick {prefix.End.Tick}, input {prefix.End.Applied}. " +
                $"Last checkpoint {recording.LastCheckpoint}. {recording.Error}",freeSpace);
        }

        private static Task<bool> Write(string folder,Lazy<RecordedMatch> frozen,string? failure,Func<string,long?> space) => Task.Run(()=>
        {
            string path=Store(folder,frozen.Value,failure!=null,space);
            if(failure!=null) WriteNew(Path.ChangeExtension(path,".txt"),Encoding.UTF8.GetBytes(failure));
            // A retained failure prefix is not a complete recording.
            return failure==null;
        });

        private bool AbandonedSolo(MatchTimeline match)
        {
            if (!game.Solo || match.End.Applied == 0) return false;
            var last = match.Input(match.End.Applied - 1);
            return last.Origin == InputOrigin.Host && last.Order.Action == Maneuver.Concede;
        }

        internal void Seal()
        {
            if (closed) return;
            closed = true;
            if (directory != null) CaptureStatus(DuelSession.CapturePending);
            using (recording)
            {
                try { Finish(); }
                catch (Exception e) when (OptionalCaptureError(e))
                {
                    if (directory != null) CaptureStatus(DuelSession.CaptureUnavailable);
                    Console.Error.WriteLine("Could not store the private match capture.");
                }
            }
        }

        public void Dispose()
        {
            Seal();
            var job=pending;
            pending=null;
            if (job == null) return;
            try
            {
                CaptureStatus(job.GetAwaiter().GetResult() ? DuelSession.CaptureSaved : DuelSession.CaptureUnavailable);
            }
            catch(Exception e) when(OptionalCaptureError(e))
            {
                CaptureStatus(DuelSession.CaptureUnavailable);
                Console.Error.WriteLine("Could not store the private match capture.");
            }
        }
    }
}
