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
        private readonly MatchLibrary? chainLibrary;
        private readonly MatchChainWriter? chain;
        private readonly Func<string,long?> freeSpace;
        private readonly Action<string> reportCapture;
        private bool closed;
        private Task<bool>? pending;

        private static int Read(string key, int fallback, int maximum = int.MaxValue) =>
            int.TryParse(Environment.GetEnvironmentVariable("CROSSING_RECORD_" + key),
                NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value > 0 && value <= maximum
                ? value : fallback;

        internal static int SnapshotEvery => Read("SNAPSHOT", MatchRecording.DefaultSnapshotEvery);
        internal static int FingerprintEvery => Read("FINGERPRINT", MatchRecording.DefaultFingerprintEvery);
        internal static int Keep => Read("KEEP", 16, 1000);

        internal HostRecordings(string? target, Duel source, HostLibrary? owner, Func<string,long?>? freeSpace=null,
            Action<string>? reportCapture=null, int? segmentEntries=null)
        {
            directory = target;
            this.freeSpace=freeSpace??MatchLibrary.Available;
            this.reportCapture = reportCapture ?? CaptureStatus;
            game = source;
            this.owner = owner;
            recording = owner != null ? owner.OpenRecording(game, SnapshotEvery, FingerprintEvery, segmentEntries) :
                game.Record(SnapshotEvery, FingerprintEvery, watch:true);
            if (owner == null && directory != null)
            {
                chainLibrary = new MatchLibrary(Path.Combine(directory, "chains"), game.Scale, this.freeSpace);
                chain = chainLibrary.NewRecordingChain();
                try
                {
                    if (segmentEntries is int entries) recording.ContinueIn(chain, targetEntries: entries);
                    else recording.ContinueIn(chain);
                }
                catch
                {
                    chain.Dispose();
                    recording.Dispose();
                    throw;
                }
            }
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
            string path = Path.Combine(folder.FullName, "host-" + Guid.NewGuid().ToString("N") + ".rcm");
            using(var data=match.Compress())
                MatchLibrary.WriteNew(path,data.Length,(freeSpace??MatchLibrary.Available)(folder.FullName),data.Drain);
            if (rotate) RotateCompleted(folder);
            return path;
        }

        internal static void RotateCompleted(DirectoryInfo folder)
        {
            const string prefix = "host-";
            try
            {
                foreach (var old in folder.GetFiles(prefix + "*")
                    .Where(f => (f.Attributes & FileAttributes.ReparsePoint) == 0 &&
                        (f.Extension is ".rcm" or ".rcmc") &&
                        Guid.TryParseExact(Path.GetFileNameWithoutExtension(f.Name)[prefix.Length..], "N", out _))
                    .OrderByDescending(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.Ordinal).Skip(Keep))
                    old.Delete();
            }
            catch (Exception error) when (OptionalCaptureError(error))
            {
                Console.Error.WriteLine("Could not rotate older private development captures.");
            }
        }

        private void Finish()
        {
            if (chain != null)
            {
                FinishDeveloperChain(chain);
                return;
            }

            if (game.Winner != -1 && recording.Error == null)
            {
                FrozenMatchChain? match;
                try { match = recording.FreezeChain(); }
                catch (Exception e) when (OptionalCaptureError(e)) { match = null; }
                if (match != null)
                {
                    // Keep the developer export independent of the player
                    // library's write or storage availability.
                    if (owner != null && game.AllActiveSeatsReady && game.Tick > 0 && !AbandonedSolo(match.Tail))
                    {
                        string mode = !game.Solo ? "Two players" : match.StartTick > 0 ? "Practice" : "Solo";
                        string result = game.Winner == RidgeOutcome.Draw ? "Draw" : game.Winner == 0 ? "West won" : "East won";
                        owner.AfterResult($"{mode} · Ridge {game.BoardCode} · {result}", match);
                    }
                    if (directory != null) pending = recording.HasRolled
                        ? Task.Run(() => StoreChain(match, null))
                        : Write(directory, new Lazy<RecordedMatch>(match.ExportTail), null, freeSpace);
                    return;
                }
            }
            // Recover the completed prefix only. A writer failure can
            // interrupt a later operation on the same simulation tick.
            if (game.Winner != -1) owner?.Warn(DuelSession.ReplayUnavailable);
            if (directory == null) return;
            var prefix = recording.RecoverChain();
            string failure = $"Interrupted at tick {game.Tick}, input {recording.AbsoluteInputCount}. " +
                $"Replay through tick {prefix.EndTick}, input {prefix.EndApplied}. " +
                $"Last checkpoint {recording.LastCheckpoint}. {recording.Error}";
            pending = recording.HasRolled
                ? Task.Run(() => StoreChain(prefix, failure))
                : Write(directory, new Lazy<RecordedMatch>(prefix.ExportTail), failure, freeSpace);
        }

        private void FinishDeveloperChain(MatchChainWriter writer)
        {
            Exception? freezeFailure = null;
            if (game.Winner != -1 && recording.Error == null)
            {
                FrozenMatchChain? frozen = null;
                try { frozen = recording.FreezeChain(); }
                catch (Exception error) when (OptionalCaptureError(error)) { freezeFailure = error; }
                if (frozen != null)
                {
                    bool rolled = recording.HasRolled;
                    pending = Task.Run(() => PublishDeveloperChain(writer, frozen, rolled));
                    return;
                }
            }

            var prefix = recording.RecoverChain();
            string failure = $"Interrupted at tick {game.Tick}, input {recording.AbsoluteInputCount}. " +
                $"Replay through tick {prefix.EndTick}, input {prefix.EndApplied}. " +
                $"Last checkpoint {recording.LastCheckpoint}. {recording.Error ?? freezeFailure?.Message}";
            pending = recording.HasRolled
                ? Task.Run(() => StoreChain(prefix, failure))
                : Write(directory!, new Lazy<RecordedMatch>(prefix.ExportTail), failure, freeSpace);
        }

        private bool PublishDeveloperChain(MatchChainWriter writer, FrozenMatchChain frozen, bool rolled)
        {
            FrozenMatchChain sealedMatch;
            try { sealedMatch = frozen.SealForDelivery(writer); }
            catch (Exception error) when (OptionalCaptureError(error))
            {
                return StoreChain(frozen, $"Could not seal the match. Replay through tick {frozen.EndTick}, " +
                    $"input {frozen.EndApplied}. {error.Message}");
            }

            // Keep the durable spool until publication succeeds, including
            // short matches that still use the single-segment capture reader.
            if (rolled) return StoreChain(sealedMatch, null);
            Store(directory!, sealedMatch.ExportTail(), failed: false, freeSpace: freeSpace);
            return true;
        }

        private bool StoreChain(FrozenMatchChain frozen, string? failure)
        {
            var root = PrivateDirectory(directory!);
            var folder = PrivateDirectory(Path.Combine(root.FullName, failure == null ? "completed" : "failed"));
            string path = Path.Combine(folder.FullName, "host-" + Guid.NewGuid().ToString("N") + ".rcmc");
            using var data = frozen.Prepare(complete: failure == null);
            MatchLibrary.WriteNew(path, data.Length, freeSpace(folder.FullName), data.Write);
            if (failure != null) WriteNew(Path.ChangeExtension(path, ".txt"), Encoding.UTF8.GetBytes(failure));
            else RotateCompleted(folder);
            return failure == null;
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
            if (directory != null) reportCapture(DuelSession.CapturePending);
            using (recording)
            {
                try { Finish(); }
                catch (Exception e) when (OptionalCaptureError(e))
                {
                    if (directory != null) reportCapture(DuelSession.CaptureUnavailable);
                    Console.Error.WriteLine("Could not store the private match capture.");
                }
            }
        }

        public void Dispose()
        {
            Seal();
            var job=pending;
            pending=null;
            try
            {
                if (job == null) return;
                bool saved = job.GetAwaiter().GetResult();
                reportCapture(saved ? DuelSession.CaptureSaved : DuelSession.CaptureUnavailable);
                if (saved && chain != null)
                {
                    try { chainLibrary!.RetireChain(chain); }
                    catch (Exception error) when (OptionalCaptureError(error))
                    { Console.Error.WriteLine("Could not retire the published development capture spool."); }
                }
            }
            catch(Exception e) when(OptionalCaptureError(e))
            {
                reportCapture(DuelSession.CaptureUnavailable);
                Console.Error.WriteLine("Could not store the private match capture.");
            }
            finally
            {
                try { chain?.Dispose(); }
                catch (Exception error) when (OptionalCaptureError(error))
                { Console.Error.WriteLine("Could not close the private development capture spool."); }
            }
        }
    }
}
