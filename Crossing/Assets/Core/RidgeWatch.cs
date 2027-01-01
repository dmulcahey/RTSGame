#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Crossing
{
    public sealed partial class MatchLibrary
    {
        public RidgeWatch OpenWatch(string id) => new RidgeWatch(OpenPlayback(id));
    }

    // One local match. No sockets, permissions, command sender or game time scale.
    // Only All opens the audience report. Think always calls Duel.View.
    public sealed partial class RidgeWatch
    {
        public const int All = -1, Minimum = 10, Maximum = 80, Scale = 10;
        private const long TickCost = 1000000L * Scale;
        private readonly Duel? live;
        private readonly MatchChainPlayback? playback;
        private MatchChainWriter? recordingChain;
        private MatchLibrary? recordingLibrary;
        private RecordedMatch? archive => playback?.CurrentSegment;
        private MatchCursor? cursor => playback?.SegmentCursor;
        // Rewinding replaces the cursor's game, including its surveys.
        private Duel game => live ?? playback!.Game;

        // Full and seat zero both describe the first seat. Select by the
        // requested audience, never by the report's seat or the map bank.
        internal static int Index(int pov,int seatCount)
        {
            if (pov < All || pov >= seatCount) throw new ArgumentOutOfRangeException(nameof(pov));
            return pov+1;
        }
#if CROSSING_PROBE || CROSSING_DIAGNOSTICS
        // The headless worker and offscreen player exercise one ordinary match.
        public static RidgeMap LiveBoard(int seed, bool compact, bool lobby)
        {
            if (!lobby) return RidgeMap.Generate(seed, compact);
            if (RidgeMap.TryRollBoard(seed, compact, RidgeConfig.Standard.CoverCount, null, out var map))
                return map;
            throw new InvalidDataException("The lobby could not roll a playable board.");
        }

        // Generate a private origin once per comparison. Only the immutable survey
        // is shared. Each arm deploys its own game and runs the actual controllers.
        private static RidgeRoster LiveRoster(Side west) =>
            RidgeRoster.Pair(west, RidgeSeats.OtherFaction(west), false);

        public static RidgeMap LiveOpening(RidgeMap survey, Side west) =>
            survey.ForRoster(LiveRoster(west)).WithPrivateDeposits();

#if CROSSING_PROBE
        internal static byte[] OpeningBytes(RidgeMap map, Side west)
        {
            using var buffer = new MemoryStream();
            using var output = new BinaryWriter(buffer);
            _ = new RidgeMap.Layers(new MatchStream(output), map, map.Scale, LiveRoster(west));
            output.Flush();
            return buffer.ToArray();
        }
#endif
        public static RidgeMap ReadOpening(RidgeMap survey, Side west, string path, string identity)
        {
            // The production origin codec validates the survey and every deposit.
            // Bound the read before allocating, including when a file is replaced.
            const int limit = sizeof(int)*(RidgeMap.Fields+2+4*RidgeLayout.MaxSites)+sizeof(ulong);
            using var reader = new BinaryReader(File.OpenRead(path));
            long size = reader.BaseStream.Length;
            if (size <= 0 || size > limit) throw new InvalidDataException("Invalid private opening length.");
            byte[] bytes = reader.ReadBytes((int)size);
            if (bytes.Length != size || reader.BaseStream.Length != size ||
                RecordedMatch.Hex(MatchRecording.Fingerprint(bytes)) != identity)
                throw new InvalidDataException("Private opening changed.");
            using var buffer = new MemoryStream(bytes, false);
            using var input = new BinaryReader(buffer);
            var origin = new RidgeMap.Layers.Origin(new MatchStream(input));
            if (buffer.Position != buffer.Length)
                throw new InvalidDataException("Trailing private opening data.");
            return origin.RestoreOpening(survey.ForRoster(LiveRoster(west)));
        }

        public string InitialState { get; private set; } = "";

        public static RidgeWatch LiveControl(Side west, RidgeMap map, int starts, string? expectedState = null)
        {
            if (!map.HasPrivateDeposits)
                throw new InvalidDataException("Realize the private opening before starting a Watch control.");
            var control = new RidgeWatch(west, RidgeConfig.Standard, map, starts);
            if (!control.game.CheckpointTerrain.SameDeposits(map))
                throw new InvalidDataException("Deployment replaced the requested private opening.");
            control.InitialState = RecordedMatch.Hex(MatchRecording.Fingerprint(control.game));
            if (expectedState != null && control.InitialState != expectedState)
                throw new InvalidDataException("Watch initial state changed before the first step.");
            return control;
        }
#endif
#if CROSSING_DIAGNOSTICS
        public bool Paired => game.Participants.Paired;
        public string RulesDigest => game.Config.Digest;
        public DuelView PrivateReport(int seat) => advancing==null ? game.View(seat) :
            throw new InvalidOperationException("Wait for the final Watch publication.");
#endif
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
        // Pin the last observation to the same tick even if multiple steps are
        // due in that final frame. The diagnostic cycle ends at this boundary.
        public int LiveStop { get; set; } = int.MaxValue;
#endif
#if CROSSING_PROBE
        internal Duel Match => game;
        // Test the unchanged accumulator beyond the public slider range.
        internal void ProbeRate(int multiplier) => speed = checked(multiplier * Scale);
#endif
        private long credit;
        private int speed = Minimum;
        private volatile bool paused;
        private (int Tick,long First,long Last)? playbackBounds;
        public int Tick => shown?.World.Tick ?? game.Tick;
        public int Winner => shown?.World.Winner ?? game.Winner;
        public bool Playback => playback != null;
        public int StartTick => playback?.StartTick ??
            (shown is { } display ? display.Chain?.StartTick ?? display.History?.StartTick :
                live?.Recording?.StartTick) ?? 0;
        public int EndTick => playback?.EndTick ?? Tick;
        public long Applied => playback?.Applied ?? shown?.Applied ?? live?.Recording?.AbsoluteInputCount ?? 0;
        public bool CanWatchAll => shown!=null || game.CanWatch;
        public int SeatCount => shown?.SeatCount ?? game.SeatCount;
        public bool CanObserve(int pov) => pov==All ? CanWatchAll : (uint)pov<(uint)SeatCount;
        public long FirstAtTick => BoundsAtTick().First;
        public long LastAtTick => BoundsAtTick().Last;

        private (long First,long Last) BoundsAtTick()
        {
            if(playback==null)
            {
                long applied=Applied;
                return (applied,applied);
            }
            int tick=playback.Tick;
            if(playbackBounds is not { } bounds || bounds.Tick!=tick)
            {
                // The immutable chain can span this tick across segments.
                // A paused desk can reuse the bounds without reopening them.
                bounds=(tick,playback.Position(tick,true),playback.Position(tick));
                playbackBounds=bounds;
            }
            return (bounds.First,bounds.Last);
        }
        public bool CanPractice => playback is { Complete:true } && CanCaptureReplayIssue &&
            game.Participants.Paired && game.AllActiveSeatsReady && game.Tick>0 && game.Winner<0;
        public bool Finished => playback == null ? Winner >= 0 :
            Tick == playback.EndTick && Applied == playback.EndApplied;
        // This local clock is independent of the recorded player's pause orders.
        public bool PlaybackPaused
        {
            get => paused;
            set
            {
                if (!Playback) throw new InvalidOperationException("Only playback can be paused.");
                paused = value || Finished;
            }
        }
        public int SpeedTenths
        {
            get => speed;
            set => speed = Math.Clamp(value, Minimum, Maximum);
        }

        public RidgeWatch(Side west, RidgeConfig config, RidgeMap map, int starts, bool freePlacement = true,
            int? guardProjectileSpeed = null)
        {
            if (!config.TrySet(RidgeConfig.FogIndex, 1, out var rules))
                throw new InvalidOperationException("AI scouting requires fog.");
            live = new Duel(Arena.Ridge, west, RidgeSeats.OtherFaction(west),
                rules, false, map, starts, freePlacement, guardProjectileSpeed:guardProjectileSpeed);
            live.OpenAudience();
        }

        internal RidgeWatch(Duel game)
        {
            live = game ?? throw new ArgumentNullException(nameof(game));
            if (game.Map!=Arena.Ridge || game.Solo || game.Phase!=RidgePhase.Idle || game.StepPending)
                throw new InvalidOperationException("Watch requires an idle local Ridge match.");
            if (!game.CanWatch)
            {
                if (game.Recording!=null)
                    throw new InvalidOperationException("A recording must open its own Watch audience.");
                game.OpenAudience();
            }
        }

        public MatchRecording StartRecording(MatchLibrary? destination = null)
        {
            if (Playback || shown!=null || Tick != 0) throw new InvalidOperationException("Start recording when opening a live match.");
            var journal=game.Record(watch:true);
            if (destination==null) return journal;
            MatchChainWriter? chain=null;
            try
            {
                chain=destination.NewRecordingChain();
                journal.ContinueIn(chain);
                recordingChain=chain;
                recordingLibrary=destination;
                return journal;
            }
            catch
            {
                try { journal.Dispose(); }
                finally { chain?.Dispose(); }
                throw;
            }
        }

        public Task StoreReplay(MatchLibrary destination,string title,MatchRecording owner)
        {
            if (!owner.Records(live) || recordingLibrary!=null && destination!=recordingLibrary)
                throw new InvalidOperationException("Foreign Watch history.");
            DrainLive();
            var replay=owner.FreezeChain();
            var chain=recordingChain;
            // Unlink before transferring the spool. The background writer
            // receives an immutable cut and no producer can append to it.
            owner.Dispose();
            return Task.Run(()=>
            {
                if(chain!=null) replay=replay.SealForDelivery(chain);
                destination.Store(title,replay);
            });
        }

        // The desk joins any live reader and writer before retiring the spool.
        public bool HasOwnedRecording => recordingChain!=null;

        public void RetireRecording(bool preserve)
        {
            var chain=recordingChain;
            if (chain==null) return;
            var destination=recordingLibrary!;
            recordingChain=null;
            recordingLibrary=null;
            if (preserve) chain.Dispose();
            else destination.RetireChain(chain);
        }

        public RidgeWatch(RecordedMatch match) : this(match, false) { }

        // Only the disposable inspection partial can request a staged cursor.
        private RidgeWatch(RecordedMatch match, bool inspection) :
            this(new MatchChainPlayback(match), inspection) { }

        internal RidgeWatch(MatchChainPlayback source, bool inspection = false)
        {
            playback = source ?? throw new ArgumentNullException(nameof(source));
            try
            {
                if (source.CurrentSegment.Staged != inspection)
                    throw new InvalidDataException(inspection ? "Expected a staged inspection." : "Watch requires a played match.");
                source.Seek(source.StartTick);
                if (inspection && !game.CanWatch) throw new InvalidDataException("Missing inspection audience.");
                if (game.Map != Arena.Ridge) throw new InvalidDataException("Watch requires Ridge.");
                paused = true;
                lens.Reset(game);
            }
            catch
            {
                source.Dispose();
                throw;
            }
        }

        public void ClosePlayback() => playback?.Dispose();

        public void Seek(int tick, long applied = -1)
        {
            if (playback == null) throw new InvalidOperationException("Only playback can seek.");
            playback.Seek(tick, applied);
            credit = 0;
            lens.Reset(game);
            if (Finished) paused = true;
        }

        public void SingleStep()
        {
            PlaybackPaused = true;
            credit = 0;
            // A clip can end with more operations at the current tick.
            if (!Finished) PlayTo(Tick < EndTick ? Tick + 1 : Tick);
        }

        private void PlayTo(int tick)
        {
            // Continuous playback checks each intervening fingerprint, even
            // when a single frame spans multiple checkpoints.
            playback!.Advance(tick);
            if (Finished) { paused = true; credit = 0; }
        }

        public int Advance(long elapsedMicros)
        {
            if (shown!=null) throw new InvalidOperationException("Live Watch owns the game.");
            if (elapsedMicros < 0) throw new ArgumentOutOfRangeException(nameof(elapsedMicros));
            if (paused) return 0;
            int before = game.Tick;
            if (Playback)
            {
                // Cap elapsed time at the clip boundary before multiplying.
                long remaining = Math.Max(1, EndTick - before);
                elapsedMicros = Math.Min(elapsedMicros, remaining * TickCost / (speed * Duel.Rate) + 1);
            }
            // Keep fractional steps through speed changes. The desk bounds gaps
            // after focus loss. Simulation actions always use complete ticks.
            credit = checked(credit + elapsedMicros * speed * Duel.Rate);
            if (Playback)
            {
                long steps = credit / TickCost;
                credit %= TickCost;
                if (steps > 0) PlayTo((int)Math.Min(EndTick, before + steps));
                return game.Tick - before;
            }
            RunTicks(credit/TickCost);
            credit-=(game.Tick-before)*TickCost;
            return game.Tick-before;
        }

        // Give the observer a publication opportunity after one simulation
        // interval of worker time. A long tick still runs to completion.
        private static readonly long PublicationInterval =
            (System.Diagnostics.Stopwatch.Frequency + Duel.Rate - 1) / Duel.Rate;

        private static long Stamp() => System.Diagnostics.Stopwatch.GetTimestamp();
        private long StepStamp(long stamp)
        {
            FixtureStepStamp(ref stamp);
            return stamp;
        }
        partial void FixtureStepStamp(ref long stamp);

        // Return only the unused grant after an interval cut. Stops, faults
        // and a completed grant never authorize another publication.
        private long RunTicks(long count,long? workerStart=null)
        {
            while (count-- > 0 && game.Winner < 0)
            {
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
                if (game.Tick >= LiveStop) break;
                if (movementOrders!=null) DispatchPlayerOrders();
#endif
#if CROSSING_PROBE
                Probe.Before(game);
                Probe.PlayStep(game);
                Probe.After(game);
#else
                game.WatchTick();
#endif
#if CROSSING_PROBE
                if(Probe.Failed) break;
#endif
                if(count>0 && workerStart.HasValue && StepStamp(Stamp())-workerStart.Value>=PublicationInterval)
                    return count;
            }
            return 0;
        }

        // The worker is the only Duel reader or writer during a live batch.
        // The desk can keep the previous generation and change perspective
        // without touching the in-progress roster, history or event queues.
        private sealed class Publication
        {
            internal readonly Duel.WorldGeneration World;
            internal readonly MatchTimeline? History;
            internal readonly FrozenMatchChain? Chain;
            internal int SeatCount => World.SeatCount;
            internal readonly int LocalApplied;
            internal readonly long Applied;
            internal readonly string? Error;
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
            internal (long Producer,long Nested) StepBytes,ReportBytes;
#endif
#if CROSSING_DIAGNOSTICS
            internal readonly string? Verified;
            internal double StepMs, ReportMs, QueueMs;
            internal long Scheduled,ReadyAt;
#endif
            internal Publication(RidgeWatch watch, MatchRecording? journal)
            {
                var match=watch.game;
                World=(watch.publish??=match.LivePublisher())(
                    System.Threading.Volatile.Read(ref watch.requested));
                Chain=journal?.PublishChain();
                History=Chain?.Tail??journal?.PublishTimeline();
                LocalApplied=journal?.InputCount??0;
                Applied=journal?.AbsoluteInputCount??0;
                Error=journal?.Error;
#if CROSSING_DIAGNOSTICS
                if(watch.VerifyDisplay) Verified=RecordedMatch.Hex(MatchRecording.Fingerprint(match));
                ReadyAt=Stamp();
#endif
            }

            internal DuelView View(int pov) => World.View(pov);
        }

        // Bound a grant by the existing focus-loss allowance. Carry every
        // fractional tick and any work still due across rate changes.
        public const long MaxGap=250000;
        // Only the desk holds the displayed publication. The writer has
        // finished copying or sharing its pages before offering a successor.
        // Keep synchronous projection and replacement on the same side of
        // the fence. Neither the recorder nor the UI receives this owner.
        private readonly object presentation=new object();
        private Publication? currentDisplay;
        private Publication? shown
        {
            get => currentDisplay;
            set
            {
                lock(presentation)
                {
                    var before=currentDisplay;
                    currentDisplay=value;
                    if(before!=value) before?.World.RetireDesk();
                }
            }
        }
        private Func<int,Duel.WorldGeneration>? publish;
        private int requested=All;
        // The desk owns credit. Only the running task spends its bounded
        // grant. It can offer one sealed head while preparing the next cut.
        private Task<Publication>? advancing;
        private Publication? offered;
        private int batch;
        public string? RecordingError => shown!=null ? shown.Error : live?.Recording?.Error;

#if CROSSING_DIAGNOSTICS
        public bool VerifyDisplay { get; set; }
        public string DisplayFingerprint => shown==null ? RecordedMatch.Hex(MatchRecording.Fingerprint(game)) :
            shown.Verified ?? throw new InvalidOperationException("Display verification was not enabled.");
        private long scheduled;
        public double WorkerStepMs { get; private set; }
        public double WorkerReportMs { get; private set; }
        public double WorkerQueueMs { get; private set; }
        public double ReadyToPollMs { get; private set; }
        // Age of the actual state submitted, including repeated frames.
        // The synchronous opening has no worker publication timestamp.
        public double ReportAgeMs => shown==null ? -1 : Ms(Stamp()-shown.ReadyAt);
        public double PublishMs { get; private set; }
        private static double Ms(long ticks) => 1000.0*ticks/System.Diagnostics.Stopwatch.Frequency;
#endif

#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
        private (long Producer,long Nested) stepBytes=(-1,-1),reportBytes=(-1,-1);
        public long ProducerStepBytes => stepBytes.Producer;
        public long NestedStepBytes => stepBytes.Nested;
        public long ProducerReportBytes => reportBytes.Producer;
        public long NestedReportBytes => reportBytes.Nested;
#endif

        private Publication Prepare()
        {
            // A failed recorder detaches itself. Retain its error for the
            // returning frame, without handing mutable history to the reader.
            var journal=game.Recording;
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
            using var allocations=RidgePreparation.Allocations.Begin();
#endif
            long start=Stamp();
            batch=(int)RunTicks(batch,StepStamp(start));
#if CROSSING_DIAGNOSTICS
            long stepped=Stamp();
#endif
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
            var step=allocations.Split();
#endif
            var ready=new Publication(this,journal);
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
            ready.StepBytes=step;
            ready.ReportBytes=allocations.Split();
#endif
#if CROSSING_DIAGNOSTICS
            ready.StepMs=Ms(stepped-start);
            ready.ReportMs=Ms(ready.ReadyAt-stepped);
            ready.Scheduled=scheduled;
            ready.QueueMs=Ms(start-ready.Scheduled);
#endif
            return ready;
        }

        private bool CanContinue(Publication ready)
        {
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
            if(ready.World.Tick>=LiveStop) return false;
#endif
            return batch>0 && !paused && ready.Error==null && ready.World.Winner<0;
        }

        private Publication Produce()
        {
            while(true)
            {
                var ready=Prepare();
                // A delayed desk gets the offered cut first, then the task
                // result. Never replace either or wait on the desk to drain.
                if(!CanContinue(ready) ||
                    System.Threading.Interlocked.CompareExchange(ref offered,ready,null)!=null)
                    return ready;
#if CROSSING_DIAGNOSTICS
                scheduled=Stamp();
#endif
            }
        }

        private void Launch()
        {
#if CROSSING_DIAGNOSTICS
            scheduled=Stamp();
#endif
            advancing=Task.Run(Produce);
        }

        private Publication? Collect(Task<Publication> task)
        {
            // Read completion first. A completed task cannot offer another
            // head after our exchange. A running successor must never block
            // delivery of its predecessor, even if the successor faults.
            bool complete=task.IsCompleted;
            var ready=System.Threading.Interlocked.Exchange(ref offered,null);
            if(ready==null)
            {
                if(!complete) return null;
                // Leave a failed task attached for repeated polling and
                // recovery. Its partially mutated game cannot be certified.
                ready=task.GetAwaiter().GetResult();
                advancing=null;
            }
            else if(complete && task.Status==TaskStatus.RanToCompletion)
            {
                // Both slots filled before this poll. Move the sealed tail
                // forward and resume only the unspent part of that same grant.
                var tail=task.GetAwaiter().GetResult();
                if(CanContinue(tail))
                {
                    offered=tail;
                    Launch();
                }
            }
            return ready;
        }

        // An explicit capture can wait for ownership, but must never present
        // that future tick. Leaving the desk also joins before closing history.
        public void DrainLive() => advancing?.GetAwaiter().GetResult();

        // The desk owns the recorder only between batches. A diagnostic
        // failure retains the last completed batch, even if it has not been
        // shown. A failed successor cannot publish its pending decisions.
        public RecordedMatch CaptureAfterBatch(MatchRecording owner, bool recover=false) =>
            FreezeAfterBatch(owner,recover).Export();

        public int PollLive(long elapsedMicros)
        {
            if(Playback) throw new InvalidOperationException("Playback uses a cursor.");
            if(elapsedMicros<0) throw new ArgumentOutOfRangeException(nameof(elapsedMicros));
#if CROSSING_DIAGNOSTICS
            WorkerStepMs=WorkerReportMs=PublishMs=WorkerQueueMs=ReadyToPollMs=0;
#endif
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
            stepBytes=reportBytes=(-1,-1);
#endif
            if(paused || elapsedMicros==0 || Finished) return 0;
            credit=checked(credit+elapsedMicros*speed*Duel.Rate);
            int before=Tick;
            if(advancing!=null)
            {
                var ready=Collect(advancing);
                if(ready==null) return 0;
                shown=ready;
                // The desk owns credit. A grant is only an upper bound.
                // Charge once, on publication, at the rates already accrued.
                credit-=(shown.World.Tick-before)*TickCost;
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
                stepBytes=shown.StepBytes;
                reportBytes=shown.ReportBytes;
#endif
#if CROSSING_DIAGNOSTICS
                WorkerStepMs=shown.StepMs;
                WorkerReportMs=shown.ReportMs;
                long polled=Stamp();
                WorkerQueueMs=shown.QueueMs;
                ReadyToPollMs=Ms(polled-shown.ReadyAt);
                PublishMs=Ms(polled-shown.Scheduled);
#endif
            }
            if(advancing==null && !Finished && credit>=TickCost)
            {
                batch=(int)Math.Min(credit/TickCost,MaxGap*Maximum*Duel.Rate/TickCost);
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
                batch=Math.Min(batch,Math.Max(0,LiveStop-Tick));
#endif
                if(batch>0)
                {
                    shown??=new Publication(this,game.Recording);
                    Launch();
                }
            }
            return Tick-before;
        }

        // All surveys update even when off screen. These reads must
        // leave the active perspective and its presentation cutoff untouched.
        public DuelView Observe(int pov)
        {
            lock(presentation) return shown?.View(pov) ?? lens.Observe(game,pov);
        }

        // Synchronous reads have no pending writer. A seek may install
        // another Duel even at the same tick. Its ReportIdentity forces a
        // cold cut without retaining any reference to the previous game.
        internal sealed class Reports
        {
            private Duel.WorldGeneration? prior;
            internal DuelView Read(Duel match,int pov)
            {
                Index(pov,match.SeatCount);
                bool full=pov==All;
                if(full && !match.CanWatch) throw new InvalidOperationException("This recording has no audience report.");
                var world=new Duel.WorldGeneration(match,prior,false,full ? 0 : 1<<pov,full);
                var report=world.View(pov);
                prior?.RetireDesk();
                prior=world;
                return report;
            }
        }

        private readonly Lens lens = new Lens();
        public DuelView Display(int pov)
        {
            if(review!=null) return review.View(pov);
            lock(presentation)
            {
                var display=shown==null ? lens.Read(game,pov) : lens.Cut(shown.View(pov),pov);
                System.Threading.Volatile.Write(ref requested,pov);
                return display;
            }
        }

        internal sealed class Lens
        {
            private int? current;
            private long through;
            private long[]? cut;

            internal void Invalidate() { current=null; cut=null; }

            internal void Reset(Duel match)
            {
                // The desk may advance before drawing its first post-seek
                // frame. Keep all events since the requested position.
                current = null;
                cut = new long[match.SeatCount+1];
                for (int pov=All;pov<match.SeatCount;++pov)
                    cut[pov+1] = match.WatchSerial(pov);
                match.BeginWatchSightings();
            }

            private readonly Reports reports=new Reports();
            internal DuelView Observe(Duel match,int pov) => reports.Read(match,pov);
            internal DuelView Read(Duel match,int pov) => Cut(Observe(match,pov),pov);
            internal DuelView Cut(DuelView report,int pov)
            {
                // Serial numbers are local to the incoming stream. Full and
                // seat zero share report.Seat but can have different histories.
                if (!report.IsPublished || !report.IsParticipantSeat(report.Seat) ||
                    pov != (report.IsAllSeatsObserver ? All : report.Seat))
                    throw new InvalidOperationException("Watch report belongs to another audience.");
                if (current != pov)
                {
                    through = cut == null ? report.EventSerial : cut[Index(pov,cut.Length-1)];
                    current = pov;
                    cut = null;
                }
                // Retain the history. Every cue consumer, including a newly
                // visible turret, must skip events predating the switch.
                if(report.EffectsThrough>=through) return report;
                return report.WithEvents(report.Events,through);
            }
        }
    }

    public sealed partial class Duel
    {
        // Only the local observer has a report backlog. The regular view is
        // still bounded by the existing packet format and wire limits.
        private BattleHistory[]? audience;
        private long audienceSerial;
        // A seat can be read for the first time after several playback
        // steps. Track disclosed endpoints from the seek fence without
        // constructing reports or attributing pre-seek events to them.
        internal void BeginWatchSightings() => PrepareKnowledge();

        internal long WatchSerial(int pov)
        {
            RidgeWatch.Index(pov,SeatCount);
            return pov==RidgeWatch.All ? audienceSerial : shotSerial[pov];
        }
        internal void OpenAudience()
        {
            audience=new BattleHistory[SeatCount+1];
            for(int i=0;i<audience.Length;i++) audience[i]=new BattleHistory();
        }

        internal void WatchTick(bool reversed=false)
        {
            if(Winner>=0)return;
            ThinkControllers(watch:true,reversed:reversed);
#if CROSSING_PROBE
            Probe.StepBoundary(Tick);
#endif
            if(!AllActiveSeatsReady) throw new InvalidOperationException("The participants could not deploy.");
            Step();
        }

        private void WatchRecord(int pov,BattleEvent item)
        {
            if(audience==null)return;
            var log=audience[RidgeWatch.Index(pov,SeatCount)];
#if CROSSING_PROBE
            Probe.Event(pov,item);
#endif
            int window = BattleEvent.ObserverWindow(Config, Participants);
            BattleEvent.Retain(log, item, window, BattleEvent.NetworkLimit);
        }

        private void AudienceEvent(BattleEvent item)
        {
            if(audience==null)return;
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
            if(item.Damage>0) WatchDamage+=item.Damage;
#endif
            item.Tick=Tick;
            item.Serial=checked(audienceSerial+1);
            if(item.Phase==RidgeEventPhase.Launch) item.LaunchSerial=item.Serial;
            WatchRecord(RidgeWatch.All,item);
            audienceSerial=item.Serial;
        }

        internal DuelView AudienceView()=>WatchReport(RidgeWatch.All);

        // Every worker sees the same immutable columns, origin grid and
        // authority revision. No sighting, history or report escapes before
        // all workers join. A failed preparation leaves the stream intact.
        // The writer pins only its current cut. If a preparation fails,
        // Number, previous page ownership and every opened lens stay put.
        // Only the display sets live demand. Diagnostic observations and
        // history readers must not redirect the subsequent worker.
        internal Func<int,WorldGeneration> LivePublisher() => Publisher(true,false,true);

#if CROSSING_CHECKS
        internal Func<WorldGeneration> WatchPublisher(bool? parallel=null)
        {
            var stream=Publisher(true,parallel);
            return () => stream(Participants.All);
        }
#endif

        // The host admits demand before publication. Reliable events travel
        // with its own cursor, never a spectator history or a private copy.
        internal object ReportIdentity => units.Hot.ReportIdentity;
        internal Func<int,WorldGeneration> NetworkPublisher() => Publisher(false,null);

        private Func<int,WorldGeneration> Publisher(bool watch,bool? parallel,bool live=false)
        {
            WorldGeneration? current=null;
            int busy=0;
            return requested =>
            {
                if(System.Threading.Interlocked.CompareExchange(ref busy,1,0)!=0)
                    throw new InvalidOperationException("A publisher already has a writer.");
                try
                {
                    var next=live ? new WorldGeneration(this,current,false,primary:requested) :
                        new WorldGeneration(this,current,parallel,requested,watch,!watch);
                    return current=next;
                }
                finally { System.Threading.Volatile.Write(ref busy,0); }
            };
        }

        partial void PreparedViewer(int seat,(CampusReport Works,int Pad)[] homes);

        internal DuelView WatchReport(int pov)
        {
            if(audience==null) throw new InvalidOperationException();
            RidgeWatch.Index(pov,SeatCount);
            bool all=pov==RidgeWatch.All;
            return AttachHistory(PublishedRidgeView(all ? 0 : pov,all,watch:true),pov);
        }

        private DuelView AttachHistory(DuelView v,int pov)
        {
            var log=audience![RidgeWatch.Index(pov,SeatCount)];
            v.Events=log.Snapshot();
            if(v.IsAllSeatsObserver)
            {
                v.EventSerial=audienceSerial;
                v.EffectsThrough=0;
            }
            return v;
        }
    }
}
