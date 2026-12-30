#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Crossing
{
    public sealed partial class Duel
    {
        // The event history has already applied seat disclosure. The indexed
        // read does not construct a view or charge its publication counters.
        internal object RecentScenarioSeat(int seat, int limit)
        {
            var history = recentShots[seat];
            long revoked = EventsRetired(seat);
            var events = Enumerable.Range(Math.Max(0, history.Count - limit), Math.Min(limit, history.Count))
                .Select(i => history[i]).Where(e => e.Serial > revoked)
                .Select(e => new { e.Serial, e.Tick, Phase = e.Phase.ToString(), Outcome = e.Outcome.ToString() })
                .ToArray();
            return new { seat, events };
        }
    }

    // A launcher-owned disposable observation, independent of verdicts and
    // recovery histories. At most one committed sample and one pending file.
    internal sealed class ScenarioRecent
    {
        internal const string Filename = "recent.json";
        private const string Enabled = "CROSSING_TEST_RECENT";
        private const int IntervalMs = 1_000, EventLimit = 16;
        private readonly string root;
        private readonly Func<long> now;
        private readonly object gate = new();
        private long next;
        private bool published, stopped;

        internal ScenarioRecent(string root, Func<long>? clock = null)
        {
            this.root = root;
            now = clock ?? (() => Environment.TickCount64);
        }

        internal static ScenarioRecent? Open()
        {
            string? root = Environment.GetEnvironmentVariable("CROSSING_RECORD_DIR");
            return Environment.GetEnvironmentVariable(Enabled) == "1" &&
                root != null && Path.IsPathFullyQualified(root) ? new ScenarioRecent(root) : null;
        }

        internal void Stop()
        {
            lock (gate) stopped = true;
        }

        internal void Observe(Duel game)
        {
            long tickTime = now();
            if (tickTime < Volatile.Read(ref next)) return;
            lock (gate)
            {
                if (stopped || tickTime < next) return;
                Volatile.Write(ref next, tickTime + IntervalMs);
                try
                {
                    string target = Path.Combine(ScenarioFiles.DirectoryFor(root), Filename);
                    var state = new
                    {
                        schema = 1, game.Tick, game.Paused, game.Winner, game.ActiveMask, game.ConfigRevision,
                        seats = Enumerable.Range(0, game.SeatCount)
                            .Select(seat => game.RecentScenarioSeat(seat, EventLimit)).ToArray()
                    };
                    Replace(target, state);
                }
                catch (Exception error) when (HostRecordings.OptionalCaptureError(error))
                {
                    // A blocked diagnostic sink must not change the test.
                    // Keep the last successfully committed sample, if any.
                    stopped = true;
                }
            }
        }

        private void Replace(string target, object state)
        {
            string pending = target + ".partial";
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            // Never delete a pending file that a different writer owns.
            var stream = new FileStream(pending, options);
            try
            {
                using (stream) JsonSerializer.Serialize(stream, state);
                File.Move(pending, target, overwrite: published);
                published = true;
            }
            catch
            {
                File.Delete(pending);
                throw;
            }
        }
    }
}
