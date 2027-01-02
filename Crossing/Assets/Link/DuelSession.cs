#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Crossing
{
    // Own only the helper we started. Never wait on a socket or a pipe on Unity's frame loop.
    public sealed class DuelSession : IDisposable
    {
        // Startup and save requests use only the launching process's pipes.
        // A player invite grants no access to this channel.
        internal const string LibraryPipe = "CROSSING_MATCH_PIPE";
        internal const string DeveloperRecordingDirectory = "CROSSING_RECORD_DIR";
        // Every nonempty private plan uses the current marked directive layout.
        internal const int LibraryPipeVersion = 7;
        internal const string SurveyBlocked="SURVEY_BLOCKED", AddressBlocked="ADDRESS_BLOCKED";
        // READY includes rebuilding and admitting the public survey in the
        // local helper. The peer does not have an open socket at this point.
        internal const int StartupTimeoutMs = 30 * 1000;
        // Reading and writing the same private archive share one slow-storage
        // allowance. On retirement this is one elapsed deadline for all jobs.
        internal const int StorageTimeoutMs = 60 * 1000;
        internal const int RecordingGraceMs = 2000;
        internal const byte SaveRequest = 1, IssueRequest = 2;
        internal const string RecordingLow = "RECORDING_LOW", RecordingStopped = "RECORDING_STOPPED",
            ReplayPending = "REPLAY_PENDING", ReplaySaved = "REPLAY_SAVED", ReplayUnavailable = "REPLAY_UNAVAILABLE",
            CapturePending = "CAPTURE_PENDING", CaptureSaved = "CAPTURE_SAVED", CaptureUnavailable = "CAPTURE_UNAVAILABLE";
        internal enum WriteState { None, Pending, Confirmed, Failed, Unconfirmed }
        private volatile WriteState request, replay, capture;
        private bool outcomesClosed, lostReply, saveRefused, issueRefused;
        private readonly bool localLibrary, restoring, developerRecording;
        internal WriteState RequestState => request;
        internal WriteState ReplayState => replay;
        internal WriteState CaptureState => capture;
        internal ServerProcess.Exit? HostExit { get; private set; }
        internal int HostGraceMs => host?.GrantedGraceMs ?? 0;
#if CROSSING_PROBE
        internal (int Pid, long WorkingSetBytes) SampleHost()
        {
            lock (state)
            {
                if (disposed || host == null || Link == null)
                    throw new InvalidOperationException("Memory sampling requires an admitted local match host.");
                return (host.Id, host.SampleWorkingSet());
            }
        }
#endif
        // Read by the retiring desk after Dispose completes. Never retain
        // player names, paths, save titles or pipe text in a desk warning.
        public string RetirementWarning { get; private set; } = "";
        private readonly object state = new object();
        private volatile Task? save;
        private volatile string saveStatus = "";
        private volatile bool disposed;
        private readonly Side side;
        private readonly ServerProcess? host;
        private readonly Task<string?>? ready;
        private readonly Stopwatch startup = new Stopwatch();
        private RidgeMap? preparedSurvey;
        private readonly string address, token;
        private readonly bool solo;
        public DuelLink? Link { get; private set; }
        public string Invite { get; private set; } = "";
        public string SaveStatus => saveStatus;
        public bool Saving => save is { IsCompleted: false };
        public bool CanSave => !disposed && !Saving && localLibrary && solo && Link?.Closed == false &&
            Link.Latest is { Solo: true, Seat: 0, Tick: > 0, Winner: -1 };

        // Only a fresh loopback Solo game may change the launch speed.
        // Invitations carry no administrative choices or restore overrides.
        internal static string SpeedPrefix => "grounded." + Duel.GuardProjectileSpeed.Key + "=";

        public readonly struct GuardPilot
        {
            public readonly int Speed;
            public GuardPilot(int speed)
            {
                if (!Duel.GuardProjectileSpeed.Accepts(speed)) throw new ArgumentOutOfRangeException(nameof(speed));
                Speed=speed;
            }
        }

        public static bool ValidTransit(bool solo, int speed) =>
            solo && Duel.GuardProjectileSpeed.Accepts(speed);

        internal static bool ReadTransit(bool solo, RidgeMap? board, string option, out int speed)
        {
            speed=0;
            string prefix=SpeedPrefix;
            return board!=null && option.StartsWith(prefix,StringComparison.Ordinal) &&
                int.TryParse(option.Substring(prefix.Length),System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out speed) &&
                ValidTransit(solo,speed);
        }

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
            MatchLibrary? library = null, string? resumeId = null, int practiceTick = -1, long practiceApplied = -1,
            ReportPolicy? reports = null, GuardPilot? pilot = null)
            : this(side, solo ? "127.0.0.1" : address, Guid.NewGuid().ToString("N"), reports)
        {
            if (!Allowed(this.address)) throw new ArgumentException("Choose a private IPv4 address.");
            if (map != Arena.Ridge) throw new ArgumentOutOfRangeException(nameof(map));
            this.solo = solo;
            localLibrary = library != null;
            developerRecording = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(DeveloperRecordingDirectory));
            bool monitor = localLibrary || developerRecording;
            restoring = resumeId != null;
            if (practiceTick < -1 || practiceApplied < -1 || (practiceApplied >= 0 && practiceTick < 0) ||
                (practiceTick >= 0 && !restoring) || (restoring && (!solo || !localLibrary || string.IsNullOrEmpty(resumeId))))
                throw new ArgumentException("Choose a saved Ridge match for solo play.");
            if (restoring) { config = null; board = null; }
            if (config!=null && RidgeAdvance.StudySetupIssue(config) is { Length: >0 } issue)
                throw new ArgumentException(issue+". Adjust Admin rules or turn off progression.");
            string mode = solo ? "--bot" : "--duel";
            // Only the process owner supplies a versioned list of validated integers.
            // An invitation contains neither settings nor administrative privileges.
            var args=new List<string>{mode,this.address,"0",token,RidgeArgument};
            if (config!=null) args.Add(config.Encode());
            if (board!=null)
            {
                if(config==null || !board.Playable(config))
                    throw new ArgumentException("Choose a valid board with matching cover.");
                args.Add(board.Blueprint());
            }
            if (pilot is GuardPilot trial)
            {
                if (board==null || !ValidTransit(solo,trial.Speed))
                    throw new ArgumentException("Adjust Guard speed only for a fresh Solo match with a valid board and launch speed.");
                args.Add(SpeedPrefix+trial.Speed.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            void Status(string line)
            {
                lock (state)
                {
                    if (outcomesClosed) return;
                    if (line==RecordingLow)
                        saveStatus = solo ? "Replay space is running low. Save your game soon." : "Replay space is running low.";
                    else if (line==RecordingStopped)
                        saveStatus = solo ? "Recording stopped. You can still save this position." : "Replay recording stopped.";
                    else if (line==ReplayPending) replay = WriteState.Pending;
                    else if (line==ReplaySaved) replay = WriteState.Confirmed;
                    else if (line==ReplayUnavailable)
                    {
                        replay = WriteState.Failed;
                        saveStatus = "Could not save the completed replay.";
                    }
                    else if (line==CapturePending) capture = WriteState.Pending;
                    else if (line==CaptureSaved) capture = WriteState.Confirmed;
                    else if (line==CaptureUnavailable) capture = WriteState.Failed;
                }
            }
            preparedSurvey=board?.Survey;
            startup.Start();
            host=new ServerProcess(path,args.ToArray(),monitor ? Status : null);
            // HostLibrary.Open waits for this handshake before it can
            // generate the survey. Its blocking pipe must not queue behind
            // an earlier session's shutdown on the shared worker pool.
            string? ReadReady()
            {
                try
                {
                    if (monitor)
                    {
                        using var writer = ServerProcess.RequestWriter(host.Input);
                        writer.Write(LibraryPipeVersion);
                        writer.Write((byte)(library==null ? 0 : library.PressureFixture ? 2 : 1));
                        if (library != null)
                        {
                            writer.Write(library.Folder);
                            writer.Write((byte)side);
                            writer.Write(resumeId ?? "");
                            writer.Write(practiceTick);
                            writer.Write(practiceApplied);
                        }
                    }
                    return host.Output.ReadLine();
                }
                catch (Exception e) when (e is IOException or InvalidOperationException)
                {
                    // The owner can cancel a lobby before the first Poll.
                    return null;
                }
            }
            try
            {
                ready = Task.Factory.StartNew(ReadReady, System.Threading.CancellationToken.None,
                    TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
            }
            catch
            {
                host.Dispose();
                throw;
            }
        }

        private bool CompleteRequest(WriteState result, string? message = null)
        {
            lock (state)
            {
                if (outcomesClosed || request != WriteState.Pending) return false;
                request = result;
                lostReply |= result == WriteState.Unconfirmed;
                if (result != WriteState.Unconfirmed)
                {
                    if (message == null) issueRefused = result == WriteState.Failed;
                    else saveRefused = result == WriteState.Failed;
                }
                if (message != null) saveStatus = message;
                return true;
            }
        }

        private void ExpireRequest()
        {
            if (request != WriteState.Pending) return;
            request = WriteState.Unconfirmed;
            saveStatus = "Could not confirm a save or recording.";
        }

        // Shares the save fence and owner pipe, never a network channel. Only
        // the helper can freeze the recording and assign its exact cursor.
        public Task<string?> CaptureIssue(int tick, int revision, long decided)
        {
            lock (state)
            {
                if (!CanSave || host == null || Link?.Latest is not { Paused:true } v ||
                    v.Tick != tick || v.ConfigRevision != revision || decided != Link.SubmittedOrders)
                    return Task.FromResult<string?>(null);
                request = WriteState.Pending;
                var pending = Task.Run(() =>
                {
                    try
                    {
                        using (var writer = ServerProcess.RequestWriter(host.Input))
                        {
                            writer.Write(IssueRequest);
                            writer.Write(decided);
                            writer.Write(tick);
                            writer.Write(revision);
                        }
                        string? reply = host.Output.ReadLine();
                        bool staged = reply != null && Guid.TryParseExact(reply, "N", out _);
                        bool received = CompleteRequest(staged ? WriteState.Confirmed : Refusal(reply));
                        return received && staged ? reply : null;
                    }
                    catch (Exception e) when (e is IOException or InvalidOperationException)
                    {
                        CompleteRequest(WriteState.Unconfirmed);
                        return null;
                    }
                });
                save = pending;
                return pending;
            }
        }

        private static WriteState Refusal(string? reply) =>
            reply is "TITLE" or "SPACE" or "ERROR" ? WriteState.Failed : WriteState.Unconfirmed;

        public void Save(string title, IReadOnlyList<PlanRow>? plan = null)
        {
            lock (state)
            {
                if (disposed || Saving) return;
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
                request = WriteState.Pending;
                saveStatus = "Saving…";
                save = Task.Run(() =>
                {
                    const string unknown = "Could not confirm the save. Check Saves & replays.";
                    try
                    {
                        using (var writer = ServerProcess.RequestWriter(host.Input))
                        {
                            writer.Write(SaveRequest);
                            writer.Write(through);
                            writer.Write(title);
                            writer.Write(draft);
                        }
                        string? reply = host.Output.ReadLine();
                        var result = reply is "SAVED" or "POSITION" ? WriteState.Confirmed : Refusal(reply);
                        CompleteRequest(result, reply switch
                        {
                            "SAVED" => "Saved to your library.",
                            "TITLE" => "Choose a short, single-line title.",
                            "SPACE" => "Not enough space to save. Free storage and try again.",
                            "POSITION" => "Position saved. Replay starts here.",
                            "ERROR" => "Could not save this game. Check your match folder.",
                            _ => unknown
                        });
                    }
                    catch (Exception e) when (e is IOException or InvalidOperationException)
                    {
                        CompleteRequest(WriteState.Unconfirmed, unknown);
                    }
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
                if (startup.ElapsedMilliseconds > (restoring ? StorageTimeoutMs : StartupTimeoutMs))
                    throw new TimeoutException("Server did not start.");
                return;
            }
            int port=ReadyPort(ready.GetAwaiter().GetResult(),restoring);
            Link = new DuelLink(address, port, token, side, solo, restoring, reports, preparedSurvey);
            preparedSurvey=null;
            if (!solo) Invite = $"crossing://{address}/{port}/{token}";
        }

        internal static int ReadyPort(string? response,bool restoring)
        {
            string[] parts=(response ?? "").Split(' ');
            if(parts.Length==2 && parts[0]=="READY" && int.TryParse(parts[1],out int port) &&
                port>=1 && port<=65535) return port;
            if(response==AddressBlocked) throw new IOException("Server could not open the selected address.");
            if(restoring) throw new IOException("Could not open this position. Check the match and faction.");
            if(parts.Length==2 && parts[0]==SurveyBlocked &&
                int.TryParse(parts[1],System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out int seed))
                throw new IOException($"Survey {seed} cannot support this opening.");
            throw new IOException("Server stopped before opening the match.");
        }

        public void Dispose() => Retire(StorageTimeoutMs);

        // Keep the live order fence intact through the owner response. The
        // retiring worker owns the link and child. A request and a replay
        // cannot each restart the deadline. The bounded process reap and
        // status-thread join are separate cleanup after the write budget.
        internal void Retire(int budgetMs)
        {
            if (budgetMs < 0 || budgetMs > StorageTimeoutMs) throw new ArgumentOutOfRangeException(nameof(budgetMs));
            Task? pending;
            lock (state)
            {
                if (disposed) return;
                disposed = true;
                pending = save;
            }
            var clock = Stopwatch.StartNew();
            bool expired = false;
            int Remaining() => expired ? 0 : (int)Math.Max(0, budgetMs - clock.ElapsedMilliseconds);
            bool ExpectedReplay() => localLibrary && Link?.Latest is { Tick: > 0 } final &&
                (!solo || final.Winner != RidgeOutcome.Playing);
            bool ExpectedCapture() => developerRecording && Link?.Latest is { Tick: > 0 };
            bool Outstanding(WriteState write, bool expected) =>
                write == WriteState.Pending || (expected && write == WriteState.None);
            int Drain() => Outstanding(replay, ExpectedReplay()) || Outstanding(capture, ExpectedCapture())
                ? Remaining() : 0;
            try
            {
                try
                {
                    if (pending != null && !pending.Wait(Remaining()))
                    {
                        expired = true;
                        lock (state) ExpireRequest();
                    }
                }
                finally { Link?.Dispose(); }
            }
            finally
            {
                if (host != null)
                {
                    int grace = Link == null ? 0 : localLibrary || developerRecording ? RecordingGraceMs : 250;
                    try { HostExit = host.Stop(Math.Min(grace, Remaining()), Link == null ? null : Drain); }
                    finally
                    {
                        // A completed request may have missed the last desk poll.
                        // Keep refusals until a successful retry of the same kind.
                        // Do not let a late pipe worker revise the final outcome.
                        lock (state)
                        {
                            outcomesClosed = true;
                            ExpireRequest();
                            if (Outstanding(replay, ExpectedReplay())) replay = WriteState.Unconfirmed;
                            if (Outstanding(capture, ExpectedCapture())) capture = WriteState.Unconfirmed;
                            bool failed = saveRefused || issueRefused ||
                                replay == WriteState.Failed || capture == WriteState.Failed;
                            if (lostReply || request == WriteState.Unconfirmed || replay == WriteState.Unconfirmed ||
                                capture == WriteState.Unconfirmed)
                                RetirementWarning = failed ? "A recording failed and another could not be confirmed." :
                                    "Could not confirm a save or recording.";
                            else if (failed) RetirementWarning = "A save or recording could not be written.";
                        }
                    }
                    if (HostExit == ServerProcess.Exit.Unreaped) throw new TimeoutException("Match server did not exit.");
                }
            }
        }
    }
}
