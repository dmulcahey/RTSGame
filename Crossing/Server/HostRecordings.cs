#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Crossing
{
    // Opt in on the authority's machine only. Neither the target directory
    // nor a session token, address or other connection data belongs in a match.
    internal sealed class HostRecordings : IDisposable
    {
        private readonly string directory;
        private readonly Duel game;
        private readonly MatchRecording recording;
        private bool closed;

        private static int Read(string key, int fallback, int maximum = int.MaxValue) =>
            int.TryParse(Environment.GetEnvironmentVariable("CROSSING_RECORD_" + key),
                NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value > 0 && value <= maximum
                ? value : fallback;

        internal static int SnapshotEvery => Read("SNAPSHOT", MatchRecording.DefaultSnapshotEvery);
        internal static int FingerprintEvery => Read("FINGERPRINT", MatchRecording.DefaultFingerprintEvery);
        internal static int Keep => Read("KEEP", 16, 1000);

        private HostRecordings(string target, Duel source)
        {
            directory = target;
            game = source;
            recording = game.Record(SnapshotEvery, FingerprintEvery, watch:game.Map == Arena.Ridge);
        }

        internal static HostRecordings? Start(Duel game)
        {
            string? root = Environment.GetEnvironmentVariable("CROSSING_RECORD_DIR");
            if (string.IsNullOrEmpty(root)) return null;
            try { return new HostRecordings(PrivateDirectory(root).FullName, game); }
            catch (Exception e) when (OptionalCaptureError(e))
            {
                Console.Error.WriteLine("Private match capture unavailable. Continuing without recording.");
                return null;
            }
        }

        private static bool OptionalCaptureError(Exception e) =>
            e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
                or InvalidOperationException or OverflowException or NotSupportedException;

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
        internal static void WriteNew(string path, byte[] content)
        {
            string pending = path + ".partial";
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = Owner;
            var stream = new FileStream(pending, options);
            try
            {
                using (stream)
                {
                    stream.Write(content);
                    stream.Flush(true);
                }
                File.Move(pending, path);
            }
            catch
            {
                File.Delete(pending);
                throw;
            }
        }

        internal static string Store(string directory, RecordedMatch match, bool failed)
        {
            var root = PrivateDirectory(directory);
            var folder = PrivateDirectory(Path.Combine(root.FullName, failed ? "failed" : "completed"));
            const string prefix = "host-";
            string path = Path.Combine(folder.FullName, prefix + Guid.NewGuid().ToString("N") + ".rcm");
            WriteNew(path, match.Encode());
            // Only completed host captures take part in rotation. Never
            // replace an older file, follow a link or prune failures.
            if (!failed)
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
                RecordedMatch? match;
                try { match = recording.Capture(); }
                catch (Exception e) when (OptionalCaptureError(e)) { match = null; }
                if (match != null)
                {
                    Store(directory, match, false);
                    return;
                }
            }
            // A step may have interrupted a mutation. Preserve the replayable
            // prefix through the last complete mark, never an untrusted tail.
            var prefix = recording.LastValid();
            string path = Store(directory, prefix, true);
            WriteNew(Path.ChangeExtension(path, ".txt"), Encoding.UTF8.GetBytes(
                $"Interrupted at tick {game.Tick}, input {recording.InputCount}. " +
                $"Replay through tick {prefix.EndTick}, input {prefix.InputCount}. " +
                $"Last checkpoint {recording.LastCheckpoint}. {recording.Error}"));
        }

        public void Dispose()
        {
            if (closed) return;
            closed = true;
            using (recording)
            {
                try { Finish(); }
                catch (Exception e) when (OptionalCaptureError(e))
                {
                    Console.Error.WriteLine("Could not store the private match capture.");
                }
            }
        }
    }
}
