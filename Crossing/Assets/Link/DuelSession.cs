#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Crossing
{
    // Own only the helper we started. Never wait on a socket or a pipe on Unity's frame loop.
    public sealed class DuelSession : IDisposable
    {
        // Startup and save requests use only the launching process's pipes.
        // A player invite grants no access to this channel.
        internal const string LibraryPipe = "CROSSING_MATCH_PIPE";
        internal const int LibraryPipeVersion = 3;
        internal const byte SaveRequest = 1, IssueRequest = 2;
        internal const string RecordingLow = "RECORDING_LOW", RecordingStopped = "RECORDING_STOPPED",
            ReplayUnavailable = "REPLAY_UNAVAILABLE";
        private readonly bool localLibrary, restoring;
        private readonly object state = new object();
        private volatile Task? save;
        private volatile string saveStatus = "";
        private volatile bool disposed;
        private readonly Side side;
        private readonly Process? host;
        private readonly Task<string?>? ready;
        private readonly Stopwatch startup = Stopwatch.StartNew();
        private readonly string address, token;
        private readonly bool solo;
        public DuelLink? Link { get; private set; }
        public string Invite { get; private set; } = "";
        public string SaveStatus => saveStatus;
        public bool Saving => save is { IsCompleted: false };
        public bool CanSave => !disposed && !Saving && localLibrary && solo && Link?.Closed == false &&
            Link.Latest is { Solo: true, Seat: 0, Tick: > 0, Winner: -1 };

        internal static readonly string RidgeArgument = ((int)Arena.Ridge).ToString(System.Globalization.CultureInfo.InvariantCulture);
        private readonly ReportPolicy? reports;

        private DuelSession(Side side, string address, string token, ReportPolicy? reports)
        {
            this.reports = reports;
            this.side = side;
            this.address = address;
            this.token = token;
        }

        public DuelSession(string path, Side side, Arena map, bool solo, string address, RidgeConfig? config = null, RidgeMap? board = null,
            MatchLibrary? library = null, string? resumeId = null, int practiceTick = -1, int practiceApplied = -1,
            ReportPolicy? reports = null)
            : this(side, solo ? "127.0.0.1" : address, Guid.NewGuid().ToString("N"), reports)
        {
            if (!Allowed(this.address)) throw new ArgumentException("Choose a private IPv4 address.");
            if (map != Arena.Ridge) throw new ArgumentOutOfRangeException(nameof(map));
            this.solo = solo;
            localLibrary = library != null;
            restoring = resumeId != null;
            if (practiceTick < -1 || practiceApplied < -1 || (practiceApplied >= 0 && practiceTick < 0) ||
                (practiceTick >= 0 && !restoring) || (restoring && (!solo || !localLibrary || string.IsNullOrEmpty(resumeId))))
                throw new ArgumentException("Choose a saved Ridge match for solo play.");
            if (restoring) { config = null; board = null; }
            string mode = solo ? "--bot" : "--duel";
            // Only the process owner supplies a versioned list of validated integers.
            // An invitation contains neither settings nor administrative privileges.
            string rules = config != null ? " " + config.Encode() : "";
            if(board!=null)
            {
                if(config==null || board.CoverCount!=config.CoverCount || !board.Playable())
                    throw new ArgumentException("Choose a valid board with matching cover.");
                rules+=" "+board.Blueprint();
            }
            var info = new ProcessStartInfo
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardInput = localLibrary, RedirectStandardError = localLibrary,
                FileName = Path.GetFullPath(path), Arguments = $"{mode} {this.address} 0 {token} {RidgeArgument}{rules}"
            };
            if (localLibrary) info.EnvironmentVariables[LibraryPipe] = "1";
            else info.EnvironmentVariables.Remove(LibraryPipe);
            host = Process.Start(info) ?? throw new IOException("Server unavailable.");
            if (localLibrary)
            {
                host.ErrorDataReceived += (_, line) =>
                {
                    if (line.Data == RecordingLow)
                        saveStatus = solo ? "Replay space is running low. Save your game soon." : "Replay space is running low.";
                    else if (line.Data == RecordingStopped)
                        saveStatus = solo ? "Recording stopped. You can still save this position." : "Replay recording stopped.";
                    else if (line.Data == ReplayUnavailable) saveStatus = "Could not save the completed replay.";
                };
                host.BeginErrorReadLine();
            }
            ready = Task.Run(() =>
            {
                try
                {
                    if (library != null)
                    {
                        using var writer = Requests(host);
                        writer.Write(LibraryPipeVersion);
                        writer.Write(library.Folder);
                        writer.Write((byte)side);
                        writer.Write(resumeId ?? "");
                        writer.Write(practiceTick);
                        writer.Write(practiceApplied);
                    }
                    return host.StandardOutput.ReadLine();
                }
                catch (Exception e) when (e is IOException or InvalidOperationException)
                {
                    // The owner can cancel a lobby before the first Poll.
                    return null;
                }
            });
        }

        private static BinaryWriter Requests(Process child) =>
            new BinaryWriter(child.StandardInput.BaseStream, Encoding.UTF8, leaveOpen:true);

        // Shares the save fence and owner pipe, never a network channel. Only
        // the helper can freeze the recording and assign its exact cursor.
        public Task<string?> CaptureIssue(int tick, int revision, long decided)
        {
            lock (state)
            {
                if (!CanSave || host == null || Link?.Latest is not { Paused:true } v ||
                    v.Tick != tick || v.ConfigRevision != revision || decided != Link.SubmittedOrders)
                    return Task.FromResult<string?>(null);
                var pending = Task.Run(() =>
                {
                    try
                    {
                        using (var writer = Requests(host))
                        {
                            writer.Write(IssueRequest);
                            writer.Write(decided);
                            writer.Write(tick);
                            writer.Write(revision);
                        }
                        string? reply = host.StandardOutput.ReadLine();
                        return reply != null && Guid.TryParseExact(reply, "N", out _) ? reply : null;
                    }
                    catch (Exception e) when (e is IOException or InvalidOperationException) { return null; }
                });
                save = pending;
                return pending;
            }
        }

        public void Save(string title, IReadOnlyList<PlanRow>? plan = null)
        {
            lock (state)
            {
                if (Saving) return;
                if (!CanSave || host == null || Link == null)
                {
                    saveStatus = "Only an active local solo game can be saved.";
                    return;
                }
                if (string.IsNullOrWhiteSpace(title) || title.Length > MatchLibrary.TitleLimit)
                {
                    saveStatus = "Choose a short title for this save.";
                    return;
                }
                // Stdin can overtake a queued TCP directive. Wait for every
                // frame already submitted by this seat before taking the save.
                byte[] draft;
                try { draft = PlanRow.Encode(plan); }
                catch (InvalidDataException) { saveStatus = "Could not save this plan. Check the pending orders."; return; }
                long through = Link.SubmittedOrders;
                saveStatus = "Saving…";
                save = Task.Run(() =>
                {
                    const string failure = "Could not save this game. Check your match folder.";
                    try
                    {
                        using (var writer = Requests(host))
                        {
                            writer.Write(SaveRequest);
                            writer.Write(through);
                            writer.Write(title);
                            writer.Write(draft);
                        }
                        saveStatus = host.StandardOutput.ReadLine() switch
                        {
                            "SAVED" => "Saved to your library.",
                            "TITLE" => "Choose a short, single-line title.",
                            "SPACE" => "Not enough space to save. Free storage and try again.",
                            "POSITION" => "Position saved. Replay starts here.",
                            _ => failure
                        };
                    }
                    catch (Exception e) when (e is IOException or InvalidOperationException) { saveStatus = failure; }
                });
            }
        }

        public static bool Allowed(string address)
        {
            var ip = DuelWire.Address(address);
            return ip != null && ip.ToString() == address;
        }

        public static DuelSession Join(Side side, string invite, ReportPolicy? reports = null)
        {
            string[] p = invite.Trim().Split('/');
            if (p.Length != 5 || p[0] != "crossing:" || p[1] != "" || !Allowed(p[2]) ||
                !int.TryParse(p[3], out int port) || port < 1 || port > 65535 ||
                !DuelWire.ValidToken(p[4]))
                throw new FormatException("Copy the complete private match link before joining.");
            return new DuelSession(side, p[2], p[4], reports) { Link = new DuelLink(p[2], port, p[4], side, false, policy:reports) };
        }

        public void Poll()
        {
            if (disposed || Link != null || ready == null) return;
            if (!ready.IsCompleted)
            {
                if (startup.Elapsed.TotalSeconds > (restoring ? 60 : 10))
                    throw new TimeoutException("Server did not start.");
                return;
            }
            string[] parts = (ready.GetAwaiter().GetResult() ?? "").Split(' ');
            if (parts.Length != 2 || parts[0] != "READY" || !int.TryParse(parts[1], out int port) ||
                port < 1 || port > 65535)
                throw new IOException(restoring ? "Could not open this position. Check the match and faction."
                    : "Server could not open the selected address.");
            Link = new DuelLink(address, port, token, side, solo, restoring, reports);
            if (!solo) Invite = $"crossing://{address}/{port}/{token}";
        }

        public void Dispose()
        {
            Task? pending;
            lock (state)
            {
                if (disposed) return;
                disposed = true;
                pending = save;
            }
            try { pending?.Wait(5000); }
            finally { Close(); }
        }

        private void Close()
        {
            try { Link?.Dispose(); }
            finally { StopHost(); }
        }

        private void StopHost()
        {
            if (host == null) return;
            try
            {
                // Before connection there is no peer to signal a graceful
                // exit. Stop only the process started by this session.
                if (host.HasExited || (Link != null && host.WaitForExit(localLibrary ? 2000 : 250))) return;
                host.Kill();
                if (!host.WaitForExit(500)) throw new TimeoutException("Match server did not exit.");
            }
            catch (InvalidOperationException) { }
            finally { host.Dispose(); }
        }
    }
}
