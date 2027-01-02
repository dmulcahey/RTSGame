#nullable enable
using System;
using System.IO;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Crossing
{
    // Only the parent process owns these redirected handles. No Peer can
    // supply a folder, load a recording, select a branch or request a save.
    internal sealed class HostLibrary : IDisposable
    {
        internal readonly MatchLibrary Library;
        internal readonly Duel? Restored;
        private MatchChainPlayback? continueFrom;
        internal readonly Side West;
        private readonly BinaryReader input;
        private readonly TextWriter replies, notices;
        private Task<(long Through, string? Title, PlanRow[] Draft, int Tick, int Revision)?>? request;
        // One ordered private pipe. Apart from the active writer, allow
        // one pinned save. Until a slot reopens only a request descriptor
        // may be read ahead, never another copy of the match.
        private readonly Channel<(string? Title,FrozenMatchChain? Frozen,PlanRow[] Draft,bool PositionOnly,RidgeMap? Terrain)> saves=
            Channel.CreateBounded<(string?,FrozenMatchChain?,PlanRow[],bool,RidgeMap?)>(new BoundedChannelOptions(1)
        {
            SingleReader=true, SingleWriter=true, FullMode=BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations=false
        });
        private readonly Task writing;
        private Task<bool>? admission;
        internal int WaitingWrites => saves.Reader.Count;
        private (string Title, FrozenMatchChain Frozen)? completed;
        private MatchRecording? capture;
        private MatchChainWriter? chain;
        private bool warned, stopped;

        internal void Observe(MatchRecording recording) => capture = recording;

        internal MatchRecording OpenRecording(Duel game, int snapshot, int fingerprint, int? segmentEntries = null)
        {
            if (chain != null) throw new InvalidOperationException("This host already owns a recording.");
            using var prior = continueFrom;
            continueFrom = null;
            var writer = Library.NewRecordingChain();
            MatchRecording? recorder = null;
            try
            {
                if (prior == null) recorder = game.Record(snapshot, fingerprint, watch: true);
                else if (prior.SegmentCount == 1) recorder = game.Continue(prior.CurrentSegment);
                else
                {
                    var previous = prior.CurrentSegment;
                    writer.Import(prior);
                    recorder = game.Record(previous.SnapshotEvery, previous.FingerprintEvery, seed: previous.Seed);
                }
                if (segmentEntries is int entries) recorder.ContinueIn(writer, targetEntries: entries);
                else recorder.ContinueIn(writer);
                chain = writer;
                return recorder;
            }
            catch
            {
                recorder?.Dispose();
                writer.Dispose();
                throw;
            }
        }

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

        internal static HostLibrary? Open(bool solo, Func<string,long?>? freeSpace = null)
        {
            if (Environment.GetEnvironmentVariable(DuelSession.LibraryPipe) != "1") return null;
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected)
                throw new InvalidDataException();
            try { return Connect(solo, new BinaryReader(Console.OpenStandardInput()), Console.Out, Console.Error, freeSpace); }
            catch (Exception e) when (HostRecordings.OptionalCaptureError(e))
            {
                // Do not echo local filenames or data from an unreadable file.
                throw new InvalidDataException("Could not open this match.");
            }
        }

        internal static HostLibrary? Connect(bool solo, BinaryReader input, TextWriter replies, TextWriter notices,
            Func<string,long?>? freeSpace = null)
        {
            if (input.ReadInt32() != DuelSession.LibraryPipeVersion) throw new InvalidDataException();
            // A developer capture can use the status pipe without opening a
            // player library, reading owner requests or accepting a path.
            return input.ReadByte() switch
            {
                0 => null,
                1 => new HostLibrary(solo, input, replies, notices, freeSpace),
#if CROSSING_FIELD_FIXTURE || CROSSING_CHECKS
                2 when solo => new HostLibrary(solo, input, replies, notices, freeSpace, preparation:true),
#endif
                _ => throw new InvalidDataException()
            };
        }

        private HostLibrary(bool solo, BinaryReader input, TextWriter replies, TextWriter notices,
            Func<string,long?>? freeSpace, bool preparation=false)
        {
            this.input = input;
            this.replies = replies;
            this.notices = notices;
            string folder=input.ReadString();
#if CROSSING_FIELD_FIXTURE || CROSSING_CHECKS
            if (preparation) Library = new MatchLibrary(folder, freeSpace ?? MatchLibrary.Available);
            else
#endif
                Library = new MatchLibrary(folder, RidgeScale.Default, freeSpace ?? MatchLibrary.Available);
            West = (Side)input.ReadByte();
            string id = input.ReadString();
            int tick = input.ReadInt32();
            long applied = input.ReadInt64();
            if (preparation && (id.Length==0 || tick!=-1 || applied!=-1)) throw new InvalidDataException();
            if (tick < -1 || applied < -1 || (applied >= 0 && tick < 0) || (tick >= 0 && id.Length == 0))
                throw new InvalidDataException();
            if (id.Length != 0)
            {
                if (!solo) throw new InvalidDataException();
                // OpenPlayback verifies the complete body and its summary.
                var source = Library.OpenPlayback(id, atEnd: tick < 0);
                try
                {
                    if (tick >= 0) source.Seek(tick, applied);
                    Restored = source.Game;
                    if (tick >= 0) Restored.TakeCommand();
                    if (Restored.West != West || !Restored.Solo || Restored.Map != Arena.Ridge ||
                        Restored.Tick == 0 || !Restored.AllActiveSeatsReady || Restored.Winner != -1)
                        throw new InvalidDataException();
                    if (tick < 0) continueFrom = source;
                    else source.Dispose();
                }
                catch
                {
                    source.Dispose();
                    throw;
                }
            }
            writing=WriteSaves();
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
            catch (InvalidDataException) { return (-1,null,Array.Empty<PlanRow>(),-1,-1); }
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
            if (request == null || !request.IsCompleted || admission is { IsCompleted:false }) return;
            if(admission!=null && !admission.GetAwaiter().GetResult()) return;
            var next = request.GetAwaiter().GetResult();
            if (next == null) { request = null; return; }
            var (through, title, draft, tick, revision) = next.Value;
            if (through > received) return;
            request = through<0 ? null : Task.Run(Next);
            bool positionOnly=game.Recording==null;
            FrozenMatchChain? frozen=null;
            if(through>=0 && game.Solo && game.AllActiveSeatsReady && game.Tick>0 && game.Winner==RidgeOutcome.Playing &&
                (title!=null || game.Paused && !game.StepPending && through==received &&
                    game.Tick==tick && game.ConfigRevision==revision && !positionOnly))
            {
                try { frozen=game.Recording?.FreezeChain() ?? new FrozenMatchChain(default,Freeze(game)); }
                catch(Exception e) when(HostRecordings.OptionalCaptureError(e)) { }
            }
            // Errors share the FIFO so replies cannot pass an earlier save.
            var terrain=frozen!=null && title!=null ? game.CheckpointTerrain : null;
            if(!saves.Writer.TryWrite((title,frozen,draft,positionOnly,terrain)))
                throw new InvalidOperationException("Lost private save admission.");
            admission=saves.Writer.WaitToWriteAsync().AsTask();
        }

        private async Task WriteSaves()
        {
            await foreach(var (title,frozen,draft,positionOnly,terrain) in saves.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    if(frozen==null) Reply("ERROR");
                    else if (title == null) Reply(Library.StageIssue(frozen.ExportTail()));
                    else if (terrain==null) Reply("ERROR");
                    else
                    {
                        Library.Store(title,frozen,draft,terrain);
                        Reply(positionOnly ? "POSITION" : "SAVED");
                    }
                }
                catch (MatchLibrary.InsufficientSpace) { Reply("SPACE"); }
                catch (ArgumentException) { Reply("TITLE"); }
                catch (Exception e) when (HostRecordings.OptionalCaptureError(e)) { Reply("ERROR"); }
            }
            if(completed is { } result)
            {
                completed=null;
                try
                {
                    var frozen=chain==null ? result.Frozen : result.Frozen.SealForDelivery(chain);
                    Library.Store(result.Title,frozen);
                    Warn(DuelSession.ReplaySaved);
                }
                catch(Exception e) when(HostRecordings.OptionalCaptureError(e))
                {
                    Warn(DuelSession.ReplayUnavailable);
                    return;
                }
                try { if(chain!=null) Library.RetireChain(chain); }
                catch(Exception e) when(HostRecordings.OptionalCaptureError(e))
                {
                    Console.Error.WriteLine("Saved the match; its private recording spool was retained.");
                }
            }
        }

        internal static MatchTimeline Freeze(Duel game)
        {
            if (game.Recording != null) return game.Recording.Freeze();
            // After exhaustion a manual solo save can still preserve the
            // exact current position. Do not splice in an unrecorded gap.
            if (!game.Solo || !game.AllActiveSeatsReady || game.Tick == 0 || game.Winner != -1)
                throw new InvalidOperationException("A position save requires an active solo game.");
            using var current = game.Record();
            return current.Freeze();
        }

        // Freeze the terminal cut before the final peer report. The owning
        // session outlives Play, so a slow or unavailable player library
        // cannot hold that report. Reuse the same immutable capture.
        internal void AfterResult(string title, FrozenMatchChain frozen)
        {
            completed = (title, frozen);
            Warn(DuelSession.ReplayPending);
        }

        public void Dispose()
        {
            // The next pipe read can remain blocked until this host exits.
            // Drain the admitted manual write before committing the replay.
            saves.Writer.TryComplete();
            try { writing.GetAwaiter().GetResult(); }
            finally
            {
                try { continueFrom?.Dispose(); }
                finally
                {
                    try { chain?.Dispose(); }
                    catch (Exception e) when (HostRecordings.OptionalCaptureError(e))
                    {
                        Console.Error.WriteLine("Could not close the private player recording spool.");
                    }
                }
            }
        }
    }
}
