#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Crossing
{
    // A stamp from an earlier publication can be resolved in a newer
    // prefix of that journal. Equal numbers from another match cannot.
    public readonly struct MatchPosition
    {
        internal readonly object Source;
        public readonly int Tick,Applied;
        internal MatchPosition(object source,int tick,int applied)
        { Source=source; Tick=tick; Applied=applied; }
    }

    // Derived only. Never put knowledge into canonical simulation state.
    // A private clip can start mid-match, so retain its opening separately. Bound
    // subsequent immutable checkpoints to one private block. On eviction
    // a reader replays from the nearest earlier retained checkpoint.
    internal sealed partial class MatchKnowledge
    {
        private readonly Dictionary<int,Duel.KnowledgeSnapshot> saved=new();
        private readonly Queue<int> order=new();
        private long bytes;
        internal Duel.KnowledgeSnapshot? At(int mark)
        {
            lock(saved) return saved.TryGetValue(mark,out var snapshot) ? snapshot : null;
        }

        // Resolve a nonempty checkpoint prefix under one eviction lock.
        // Only verified checkpoints of this journal enter order. A fork
        // retains just the opening, and a later publication only appends.
        internal Duel.KnowledgeSnapshot? Nearest(ReadOnlySpan<int> checkpoints,CancellationToken token,out int start)
        {
            lock(saved)
            {
                token.ThrowIfCancellationRequested();
                int last=checkpoints.Length-1;
                start=checkpoints[last];
                if(saved.TryGetValue(start,out var snapshot) || start==0) return snapshot;
                if(order.Count<last)
                {
                    // A rewind can warm old marks after newer ones. Check
                    // retained keys by mark offset, never by insertion time.
                    int target=start;
                    start=0;
                    foreach(int mark in order)
                    {
                        token.ThrowIfCancellationRequested();
                        if(mark<target && mark>start) start=mark;
                    }
                    return saved.TryGetValue(start,out snapshot) ? snapshot : null;
                }
                for(int i=last-1;i>=0;--i)
                {
                    token.ThrowIfCancellationRequested();
                    start=checkpoints[i];
                    if(saved.TryGetValue(start,out snapshot)) return snapshot;
                }
                return null;
            }
        }

        private void EvictOldest()
        {
            int expired=order.Dequeue();
            bytes-=saved[expired].Bytes;
            saved.Remove(expired);
        }

        internal void Remember(int mark,Duel game)
        {
            if(At(mark)!=null) return;
            var snapshot=game.CaptureKnowledge();
            if(mark!=0 && snapshot.Bytes>Duel.BlockLimit) return;
            lock(saved)
            {
                if(saved.ContainsKey(mark)) return;
                if(mark!=0)
                {
                    while(bytes+snapshot.Bytes>Duel.BlockLimit) EvictOldest();
                    order.Enqueue(mark);
                    bytes+=snapshot.Bytes;
                }
                saved.Add(mark,snapshot);
            }
        }

        // Recording a continuation starts a separate append-only branch.
        internal MatchKnowledge Fork()
        {
            var copy=new MatchKnowledge(window);
            if(At(0) is { } opening) copy.saved.Add(0,opening);
            return copy;
        }
    }

    public sealed class MatchTimeline
    {
        private readonly object source;
        private readonly MatchInputs inputs;
        internal readonly ArraySegment<MatchMark> Marks;
        // Immutable prefix of mark offsets. No state, perspective or
        // retention decision is cached in this index.
        internal readonly ReadOnlyMemory<int> Checkpoints;
        internal readonly MatchKnowledge Knowledge;
        internal readonly RidgeScaleSnapshot Scale;
        internal readonly int? Seed;
        internal readonly bool Staged;
        private readonly bool packed,openingStaged;
        private readonly byte[]? finalHash;
        private readonly int interval,frequency;
        public int StartTick => Marks[0].Tick;
        public MatchPosition End { get; }

        internal MatchTimeline(object identity,MatchInputs entries,ArraySegment<MatchMark> marks,
            ReadOnlyMemory<int> checkpoints,int tick,bool staged,int? seed,RidgeScaleSnapshot scale,
            MatchKnowledge knowledge,int snapshot,int fingerprint,
            bool packed=false,bool? openingStaged=null,byte[]? finalHash=null)
        {
            source=identity;
            inputs=entries;
            Marks=marks;
            Checkpoints=checkpoints;
            Staged=staged;
            this.packed=packed;
            this.openingStaged=openingStaged??staged;
            this.finalHash=finalHash;
            Seed=seed;
            Scale=scale;
            Knowledge=knowledge;
            End=new MatchPosition(identity,tick,entries.Count);
            interval=snapshot;
            frequency=fingerprint;
        }

        internal int InputTick(int index) => inputs[index].Tick;
        // Decision data belongs to this prefix. Only the bounded reader
        // below interprets the live journal's packed representation.
        internal MatchInput Input(int index) => inputs[index];
        internal void LoadDecision(int index,Duel game,MatchRecording.DecisionReader reader) =>
            reader.Load(game,inputs,index,packed);

        // The planner has already chosen the commands. Recover only its
        // compatible march proposals, bounded by this publication and seek.
        // Even a same-tick decision, pause, rejection or mark must keep its
        // exact position. Preparation never authorizes or applies an order.
        internal void Dispatch(Duel game,ref int next,int through,CancellationToken token,
            Action? afterCommand=null)
        {
            if((uint)through>inputs.Count || (uint)next>=through) throw new ArgumentOutOfRangeException(nameof(through));
            var first=inputs[next];
            if(first.Tick!=game.Tick || first.Origin is not (InputOrigin.Controller or InputOrigin.Player or InputOrigin.Host))
                throw new InvalidDataException($"Expected a command at tick {game.Tick}, operation {next}.");
            int end=next+1;
            bool revised=first.Data!=null;
            if(revised)
            {
                var plan=new MarchPlan(first.Data);
                revised=plan.Attempts<=through-next;
                if(revised)
                {
                    end=next+plan.Attempts;
                    plan.Check(inputs.Slice(next,plan.Attempts));
                    game.BeginPreparedMarch(first.Seat,plan);
                }
            }
            else if(game.ScoutProposal(first))
                while(end<through)
                {
                    token.ThrowIfCancellationRequested();
                    var row=inputs[end];
                    if(row.Tick!=first.Tick || row.Seat!=first.Seat || row.Data!=null || !game.ScoutProposal(row)) break;
                    ++end;
                }
            var nested=revised ? game.Recording : null;
            int start=nested?.InputCount ?? 0;
            bool prepared=revised || end-next>1;
            if(prepared && !revised) game.BeginPreparedMarch(first.Seat,inputs.Slice(next,end-next));
            try
            {
                while(next<end)
                {
                    token.ThrowIfCancellationRequested();
                    var item=inputs[next];
                    item.Validate(next,game.SeatCount);
                    bool ok=game.Submit(item.Seat,item.Order,item.Origin);
                    if(ok!=item.Accepted)
                        throw new InvalidDataException($"Replay diverged at tick {game.Tick}, operation {next}. " +
                            $"Seat {item.Seat} {item.Order.Action} expected accepted={item.Accepted}, got {ok}.");
                    ++next;
                    afterCommand?.Invoke();
                }
            }
            finally { if(prepared) game.EndPreparedMarch(); }
            nested?.CompleteMarch(start,first.Data!);
        }

        // Return an ordinal into the state-bearing subsequence. Equal
        // ticks can straddle several paused operations or a clip cut.
        internal int Checkpoint(int tick,int applied)
        {
            var offsets=Checkpoints.Span;
            int left=0,right=offsets.Length;
            while(left+1<right)
            {
                int mid=left+(right-left)/2;
                var candidate=Marks[offsets[mid]];
                if(candidate.Tick<=tick && candidate.Applied<=applied) left=mid;
                else right=mid;
            }
            return left;
        }

        internal int Position(int tick,bool beforeOrders=false)
        {
            if(tick<StartTick || tick>End.Tick) throw new ArgumentOutOfRangeException(nameof(tick));
            int left=0,right=inputs.Count;
            while(left<right)
            {
                int mid=left+(right-left)/2;
                int at=inputs[mid].Tick;
                if(at<tick || !beforeOrders && at==tick) left=mid+1;
                else right=mid;
            }
            return left;
        }

        public MatchPosition At(int tick,int applied=-1)
        {
            int last=Position(tick);
            if(applied==-1) applied=last;
            if(applied>last || applied<Position(tick,true))
                throw new ArgumentOutOfRangeException(nameof(applied),"The input position belongs to another tick.");
            return Stamp(tick,applied);
        }
        internal MatchPosition Stamp(int tick,int applied) => new MatchPosition(source,tick,applied);
        internal void Check(MatchPosition point)
        {
            // A stamp must name an exact boundary. Only At accepts -1 as a request.
            if(point.Source!=source || point.Applied<0)
                throw new ArgumentException("Position outside this published history.",nameof(point));
            _=At(point.Tick,point.Applied);
        }

        public MatchCursor Open(MatchPosition point) => Open(point,null);

        internal MatchCursor Open(MatchPosition point,RidgeMap? checkpointTerrain) =>
            new MatchCursor(this,point,checkpointTerrain);

        // Only a displayed, unsealed issue prefix may lack a final digest.
        // Manual saves and terminal exports carry the owner's exact digest.
        internal RecordedMatch Export(RidgeMap? openingTerrain=null)
        {
            var rows=packed ? MatchRecording.Snapshot(inputs) : inputs;
            var last=Marks[Marks.Count-1];
            bool append=last.Tick!=End.Tick || last.Applied!=End.Applied;
            var marks=new MatchMark[Marks.Count+(append ? 1 : 0)];
            Marks.CopyTo(marks);
            if(append)
            {
                var hash=finalHash??MatchRecording.Fingerprint(Open(End,openingTerrain).VerifiedGame);
                marks[marks.Length-1]=new MatchMark(End.Tick,End.Applied,hash,null);
            }
            // Only a hash-only tail can have been appended above.
            return new RecordedMatch(rows,marks,interval,frequency,Seed,openingStaged,Scale,Knowledge,Checkpoints,
                openingTerrain);
        }
    }

    public sealed partial class RidgeWatch
    {
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
        // Local recorder only. Never publish a hidden assignment to either seat.
        public int AssignedOpening => !Playback && advancing==null && game.Participants.Paired
            ? game.StartDraw : throw new InvalidOperationException("Expected a settled paired match.");

        // Independently check the menu's draw even when physical access required a different pair.
        public bool AppliedOpening(int requested)
        {
            if(Playback || advancing!=null || !game.Participants.Paired ||
               !(game.Deployment is RidgeDeployment deployment)) return false;
            int assigned=game.StartDraw;
            return assigned>=0 && deployment.RequestedDraw==requested && deployment.AssignedDraw==assigned &&
                (assigned==requested)==string.IsNullOrEmpty(deployment.DrawChange);
        }
#endif
        // MatchTimeline is one bounded segment. Never reach past the
        // displayed generation into a worker's journal.
        public MatchTimeline History => archive?.Timeline ??
            (shown is { } display ? display.History : live?.Recording is { } journal ?
                journal.PublishChain()?.Tail??journal.PublishTimeline() : null) ??
            throw new InvalidOperationException("Watch has no published recording.");
        public MatchPosition Position => cursor?.Position ?? History.End;
        private FrozenMatchChain? LiveChain => shown is { } display ? display.Chain : live?.Recording?.PublishChain();

        public MatchTimeline FreezeAfterBatch(MatchRecording owner,bool recover=false)
        {
            if(!owner.Records(live)) throw new InvalidOperationException("Foreign Watch history.");
            try { DrainLive(); }
            catch(Exception) when(recover)
            {
                return owner.RecoverPublication((offered ?? shown)?.History);
            }
            return recover && owner.Error!=null ? owner.LastValidPrefix() : owner.Freeze();
        }

        // One cursor, a single running seek and at most one replacement.
        // Only the desk changes these slots. The worker receives a bounded
        // journal prefix, never the live match or a reference to this Watch.
        private sealed class ReviewFrame
        {
            internal readonly MatchPosition Position;
            internal readonly long Applied;
            internal readonly Duel.WorldGeneration World;
            internal RidgeSeatStock SecondStock => World.SecondStock;
            internal int Selected { get; private set; }
            private readonly Lens lens;
            internal ReviewFrame(MatchCursor reader,long applied,ReviewFrame? previous,bool continuous,int primary)
            {
                Position=reader.Position;
                Applied=applied;
                Selected=primary;
                World=new Duel.WorldGeneration(reader.VerifiedGame,previous?.World,false,primary:primary);
                // Only the desk calls Cut. A rolling read carries the selected
                // lens forward while a discontinuous seek cuts all old cues.
                lens=continuous ? previous!.lens : new Lens();
            }
            internal DuelView View(int pov)
            {
                var report=lens.Cut(World.View(pov),pov);
                Selected=pov;
                return report;
            }
        }

        private readonly struct ReviewRequest
        {
            internal readonly MatchTimeline Timeline;
            internal readonly FrozenMatchChain? Chain;
            internal readonly MatchPosition Point;
            internal readonly int Tick;
            internal readonly long Applied;

            internal ReviewRequest(MatchTimeline timeline,FrozenMatchChain? chain,int tick,long applied)
            {
                Timeline=timeline;
                Chain=chain;
                Tick=tick;
                if (chain==null)
                {
                    if (applied < -1 || applied>timeline.End.Applied)
                        throw new ArgumentOutOfRangeException(nameof(applied));
                    Point=timeline.At(tick,(int)applied);
                    Applied=Point.Applied;
                }
                else
                {
                    if (tick<chain.StartTick || tick>chain.EndTick || applied < -1 || applied>chain.EndApplied)
                        throw new ArgumentOutOfRangeException(nameof(applied),"The review position is outside the published match.");
                    Point=default;
                    Applied=applied;
                }
            }
        }

        private sealed class ReviewReader
        {
            private readonly Func<IActorAllocator>? storage;
            private MatchCursor? cursor;
            private MatchChainPlayback? replay;
            private FrozenMatchChain? chainCut;
            internal ReviewFrame? Frame;
            internal Exception? Error;
            internal ReviewReader(Func<IActorAllocator>? storage) => this.storage=storage;
            internal void Release()
            {
                var old=cursor;
                var chain=replay;
                cursor=null;
                replay=null;
                chainCut=null;
                try { old?.Columns?.Dispose(); }
                finally { chain?.Dispose(); }
            }
            private MatchChainPlayback ReadChain(FrozenMatchChain history,ReviewRequest request,
                ReviewFrame? prior,CancellationToken token)
            {
                // A published cut can grow at the same tick. The default
                // position there must include the new commands. An explicit
                // position within the already sealed range can reuse the reader.
                bool covered=chainCut is { } cut &&
                    (ReferenceEquals(cut,history) || request.Tick<cut.EndTick ||
                        (request.Tick==cut.EndTick && request.Applied>=0 && request.Applied<=cut.EndApplied));
                if(!covered)
                {
                    Release();
                    replay=history.OpenPlayback(prior?.Position.Tick??request.Tick,
                        prior?.Applied??request.Applied,token);
                    chainCut=history;
                    if(storage!=null)
                    {
                        var allocator=storage();
                        token.ThrowIfCancellationRequested();
                        replay.Columns=replay.Game.OwnActorColumns(allocator);
                    }
                }
                else if(prior==null)
                    replay!.Seek(request.Tick,request.Applied,token);

                var selected=replay!;
                if(prior!=null)
                {
                    if(selected.Tick!=prior.Position.Tick || selected.Applied!=prior.Applied)
                        selected.Seek(prior.Position.Tick,prior.Applied,token);
                    selected.Advance(request.Tick,request.Applied,token);
                }
                token.ThrowIfCancellationRequested();
                return selected;
            }

            internal void Read(ReviewRequest request,ReviewFrame? prior,int primary,CancellationToken token)
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (request.Chain is { } history)
                    {
                        var selected=ReadChain(history,request,prior,token);
                        Frame=new ReviewFrame(selected.SegmentCursor,selected.Applied,prior,prior!=null,primary);
                    }
                    else
                    {
                        cursor??=new MatchCursor(request.Timeline,storage?.Invoke());
                        cursor.Follow(request.Timeline,request.Point,prior?.Position,token);
                        token.ThrowIfCancellationRequested();
                        Frame=new ReviewFrame(cursor,cursor.Applied,prior,prior!=null,primary);
                    }
                    token.ThrowIfCancellationRequested();
                    if(Frame.World.Winner!=RidgeOutcome.Playing) Release();
                    Error=null;
                }
                catch(Exception e)
                {
                    // Observe even a discarded worker's fault. A failed
                    // seek cannot substitute a half-advanced cursor.
                    Error=e;
                    Release();
                }
            }
        }

        private ReviewFrame? review;
        private ReviewReader? reviewer;
        private Func<IActorAllocator>? reviewStorage;
        private Task? seeking;
        private CancellationTokenSource? seekToken;
        private ReviewRequest? waiting;
        public bool CanReview => live!=null && !paused && (shown!=null ? shown.History is { Staged:false } :
            live.CanWatch && !live.StagedSource && live.Recording!=null);
        public bool Reviewing => review!=null;
        public bool ReviewPending => waiting.HasValue || seekToken is { IsCancellationRequested:false };
        public MatchPosition DisplayPosition => review?.Position??Position;
        public int DisplayTick => review?.Position.Tick??Tick;
        public long DisplayApplied => review?.Applied??Applied;
        public int DisplayWinner => review?.World.Winner??Winner;

        // Independent storage for a disposable reader. Never attach the
        // live writer's lease or allocator to the reconstruction worker.
        public void ConfigureReview(Func<IActorAllocator> storage)
        {
            if(reviewer!=null || ReviewPending) throw new InvalidOperationException("Review owns its allocator.");
            reviewStorage=storage??throw new ArgumentNullException(nameof(storage));
        }

        public int NextReviewTick(long elapsedMicros,ref long fraction)
        {
            if(!Reviewing) throw new InvalidOperationException("No historical display.");
            if(elapsedMicros<0) throw new ArgumentOutOfRangeException(nameof(elapsedMicros));
            if(fraction<0) throw new ArgumentOutOfRangeException(nameof(fraction));
            long remaining=(Tick-DisplayTick)*TickCost;
            // Bound accumulated debt by the published history. Keep the
            // fractional clock through speed changes and an outstanding read.
            fraction=Math.Min(remaining,Math.Min(fraction,remaining)+
                Math.Min(elapsedMicros,remaining/(speed*Duel.Rate)+1)*speed*Duel.Rate);
            if(ReviewPending) return DisplayTick;
            int next=DisplayTick+(int)(fraction/TickCost);
            fraction%=TickCost;
            return next;
        }

        public void Rewind(int tick,long applied=-1,bool continuous=false)
        {
            if(!CanReview) throw new InvalidOperationException("Rewind requires a recorded live Watch.");
            var history=LiveChain;
            var request=new ReviewRequest(history?.Tail??History,history,tick,applied);
            if(continuous && (review==null || ReviewPending || tick<DisplayTick ||
                request.Applied>=0 && request.Applied<DisplayApplied))
                throw new InvalidOperationException("Continuous review requires a published earlier position.");
            if(seeking==null) StartReview(request,continuous ? review : null);
            else
            {
                seekToken?.Cancel();
                waiting=request;
            }
        }

        private void StartReview(ReviewRequest request,ReviewFrame? prior=null)
        {
            var reader=reviewer??=new ReviewReader(reviewStorage);
            var token=(seekToken=new CancellationTokenSource()).Token;
            // Historical demand follows its selected audience without
            // redirecting the concurrently advancing live producer.
            int primary=review?.Selected??Volatile.Read(ref requested);
            seeking=Task.Run(()=>reader.Read(request,prior,primary,token));
        }

        public bool PollReview()
        {
            if(seeking==null || !seeking.IsCompleted) return false;
            bool discard=seekToken==null || seekToken.IsCancellationRequested;
            seekToken?.Dispose();
            seekToken=null;
            var finished=seeking;
            seeking=null;
            finished.GetAwaiter().GetResult();
            if(waiting is { } next)
            {
                waiting=null;
                StartReview(next);
                return false;
            }
            if(discard) return false;
            if(reviewer!.Error is Exception failure)
                throw new InvalidOperationException("Could not reconstruct this Watch position.",failure);
            review=reviewer.Frame!;
            return true;
        }

        public void ReturnLive()
        {
            if(review!=null) lens.Invalidate();
            review=null;
            waiting=null;
            // Keep the slot occupied until the worker retires. A repeated
            // scrub/return sequence can never accumulate abandoned jobs.
            if(reviewer==null) return;
            seekToken?.Cancel();
            var reader=reviewer;
            reviewer=null;
            var prior=seeking;
            seeking=Task.Run(async ()=>
            {
                try { if(prior!=null) await prior.ConfigureAwait(false); }
                finally { reader.Release(); }
            });
        }

        // Final ownership barrier for the native allocator on desk teardown.
        // Ordinary switches use ReturnLive and never wait for the worker.
        public void DrainReview()
        {
            ReturnLive();
            seeking?.GetAwaiter().GetResult();
            PollReview();
        }
    }

    // Position is (simulation tick, number of consumed records). Tick alone
    // cannot distinguish an edit, a pending single step and a second edit.
    public sealed partial class RecordedMatch
    {
        // Bound packed bytes independently of canonical work. Allow a full hour
        // of worst-case checkpoints at the production cadence in addition to
        // ordinary archive overhead. This is a decoder ceiling, never a timer.
        internal const int ArchiveCheckpointCopies = 2;
        internal const int MaximumBytes = checked(ArchiveCheckpointCopies * Duel.StateLimit);
        internal const int SnapshotReserve = 60 * 60 * Duel.Rate / MatchRecording.DefaultSnapshotEvery;
        internal const long ExpandedLimit = checked(MaximumBytes + (long)Duel.StateLimit * SnapshotReserve);
        internal const int MaximumEntries = MatchStream.CollectionBudget;
        internal readonly MatchInputs Inputs;
        internal readonly MatchMark[] Marks;
        public int SnapshotEvery { get; }
        public int FingerprintEvery { get; }
        public int? Seed { get; }
        public int StartTick => Marks[0].Tick;
        public int EndTick => Marks[Marks.Length - 1].Tick;
        public int InputCount => Inputs.Length;
        public MatchTimeline Timeline { get; }
        public MatchInput Input(int index) => Inputs[index];
        public int CheckpointCount => Timeline.Checkpoints.Length;
        public int FingerprintCount => Marks.Length;
        public bool Staged { get; }
        public int SourceVersion => FileVersion;
        public RidgeScaleSnapshot Scale { get; }
        internal int StateVersion { get; }
        public int GuardSpeedMmPerSecond { get; }
        internal bool StagedAtStart { get; }
        public string FinalFingerprint => Hex(Marks[Marks.Length - 1].Hash);
        internal static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "");

        internal RecordedMatch(MatchInputs inputs, MatchMark[] marks, int interval, int frequency, int? seed,
            bool stagedAtStart = false, RidgeScaleSnapshot? scale = null, MatchKnowledge? knowledge=null,
            ReadOnlyMemory<int>? checkpoints=null,RidgeMap? openingTerrain=null)
            : this(inputs,marks,interval,frequency,seed,stagedAtStart,scale??RidgeScale.Default,knowledge,
                InspectOpening(marks[0],scale??RidgeScale.Default,openingTerrain),checkpoints) { }

        private static (int Version,int Speed) InspectOpening(MatchMark mark,RidgeScaleSnapshot scale,
            RidgeMap? openingTerrain)
        {
            Duel.CheckpointIdentity opening=default;
            int version=mark.Inspect(scale,null,ref opening,openingTerrain);
            return (version,opening.Speed);
        }

        private RecordedMatch(MatchInputs inputs, MatchMark[] marks, int interval, int frequency, int? seed,
            bool stagedAtStart, RidgeScaleSnapshot scale, MatchKnowledge? knowledge,
            (int Version,int Speed) inspectedOpening, ReadOnlyMemory<int>? checkpoints=null)
        {
            Inputs = inputs;
            Marks = marks;
            SnapshotEvery = interval;
            FingerprintEvery = frequency;
            Seed = seed;
            Scale = scale;
            StateVersion = inspectedOpening.Version;
            GuardSpeedMmPerSecond=inspectedOpening.Speed;
            StagedAtStart = stagedAtStart;
            Staged = stagedAtStart || inputs.Any(i => i.Origin == InputOrigin.Fixture);
            Timeline=new MatchTimeline(new object(),Inputs,
                new ArraySegment<MatchMark>(Marks),checkpoints??MatchRecording.IndexCheckpoints(Marks),
                EndTick,Staged,Seed,Scale,knowledge??new MatchKnowledge(),
                SnapshotEvery,FingerprintEvery,openingStaged:StagedAtStart);
        }

        public int Position(int tick, bool beforeOrders = false) => Timeline.Position(tick,beforeOrders);

        // The archive is immutable. Every fork reconstructs its own mutable
        // objects, including unit references, previous orders and AI memories.
        public Duel Fork(int tick, int applied = -1) => Open(tick, applied).Game;

        public MatchCursor Open(int tick, int applied = -1) => Timeline.Open(Timeline.At(tick,applied));

        public void Verify()
        {
            // Do not skip a command by using a later checkpoint when validating.
            var cursor = new MatchCursor(this);
            cursor.Advance(EndTick, InputCount);
        }
    }

    public sealed class MatchCursor
    {
        private MatchTimeline match;
        private int nextMark;
        internal MatchRecording.DecisionReader? Decisions { get; private set; }
        private bool ready;
        private Duel game = null!;
        private readonly IActorAllocator? storage;
        internal Duel.ActorLease? Columns { get; set; }

        private void Install(Duel replacement,int bytes)
        {
            if(Columns!=null) Columns.Replace(replacement);
            else if(storage!=null) Columns=replacement.OwnActorColumns(storage);
            game=replacement;
            RestoredWorlds++;
            RestoredBytes+=bytes;
        }
        // Count installed state payloads (including fixture metadata) over
        // this cursor's lifetime. A cold seek can validate a later checkpoint
        // by advancing from LoadedMark without installing that later state.
        internal int RestoredWorlds { get; private set; }
        internal long RestoredBytes { get; private set; }
        internal int LoadedMark { get; private set; }
        internal int VerifiedMarks => nextMark-LoadedMark;
        public int Tick => game.Tick;
        private int consumed;
        private Action? checkCommand;
        public int Applied => consumed;
        public int RestoredTick { get; private set; }
        // Diagnostics need the failing operation and its actual state. Watch
        // can publish only after all checks through the requested position.
        internal Duel Game => game;
        internal Duel VerifiedGame => ready ? game : throw new InvalidDataException("Seek a valid replay position.");

        internal MatchCursor(RecordedMatch source) : this(source.Timeline) { }
        internal MatchCursor(MatchTimeline source,IActorAllocator? storage=null)
        { match=source; this.storage=storage; }

        internal MatchCursor(MatchTimeline source,MatchPosition point,RidgeMap? checkpointTerrain) : this(source)
        {
            source.Check(point);
            SeekValidated(point,default,checkpointTerrain);
        }

        public MatchPosition Position => match.Stamp(VerifiedGame.Tick,Applied);
        private readonly RidgeWatch.Reports reports=new RidgeWatch.Reports();
        public DuelView Observe(int pov) => reports.Read(VerifiedGame,pov);

        public void Seek(int tick, int applied = -1) => Seek(match.At(tick,applied));

        // Only a growing publication of this same journal may replace
        // the cursor source. Later commands at the same tick remain distinct.
        internal void Follow(MatchTimeline publication,MatchPosition point,MatchPosition? prior,CancellationToken token)
        {
            publication.Check(match.End);
            publication.Check(point);
            if(prior.HasValue)
            {
                // Equal counters alone cannot authorize reuse of a rolling reader.
                publication.Check(prior.Value);
                if(point.Tick<prior.Value.Tick || point.Applied<prior.Value.Applied)
                    throw new ArgumentException("Continuous review cannot go backwards.",nameof(point));
            }
            token.ThrowIfCancellationRequested();
            match=publication;
            if(prior.HasValue)
            {
                if(!ready || Tick!=prior.Value.Tick || Applied!=prior.Value.Applied) SeekValidated(prior.Value,token);
                Advance(point.Tick,point.Applied,token);
            }
            else SeekValidated(point,token);
        }

        public void Seek(MatchPosition point)
        {
            match.Check(point);
            SeekValidated(point,default);
        }

        private void SeekValidated(MatchPosition point,CancellationToken token,RidgeMap? checkpointTerrain=null)
        {
            int tick=point.Tick,applied=point.Applied;
            int checkpoint=match.Checkpoint(tick,applied);
            int mark=match.Checkpoints.Span[checkpoint];
            if (!ready || tick < Tick || applied < Applied || match.Marks[mark].Tick > Tick)
                Restore(checkpoint,token,checkpointTerrain);
            Advance(tick, applied,token);
        }

        private void Restore(int checkpoint,CancellationToken token,RidgeMap? checkpointTerrain=null)
        {
            var candidates=match.Checkpoints.Span.Slice(0,checkpoint+1);
            int at=candidates[checkpoint];
            var snapshot=match.Knowledge.Nearest(candidates,token,out int start);
            if(start!=at)
            {
                // A decoded save has canonical state but no derived terrain
                // history. Warm the missing prefix with this cursor itself,
                // checking every intervening digest before using any result.
                var mark=match.Marks[at];
                if(!ready || Tick>mark.Tick || Applied>mark.Applied || match.Marks[start].Tick>Tick)
                    LoadCheckpoint(start,snapshot,checkpointTerrain);
                Advance(mark.Tick,mark.Applied,token);
                // Advance verified both canonical state and checkpoint bytes.
                // Keep that exact world, its knowledge and its next mark.
                RestoredTick=mark.Tick;
                return;
            }
            LoadCheckpoint(at,snapshot,checkpointTerrain);
        }

        private void LoadCheckpoint(int at,Duel.KnowledgeSnapshot? snapshot,RidgeMap? checkpointTerrain)
        {
            // A verified cursor can reuse its own terrain. An owner save can
            // supply the same match's immutable terrain for its first restore.
            // Both candidates pass the checkpoint origin and digest checks.
            var survey = ready ? game.CheckpointTerrain : checkpointTerrain;
            ready = false;
            var mark=match.Marks[at];
            Install(Duel.RestoreCheckpoint(match,at,survey),mark.StateBytes);
            LoadedMark=at;
            MatchStream.Check(game.Tick == mark.Tick, "Checkpoint clock disagrees with its index.");
            if(snapshot!=null) game.RestoreKnowledge(snapshot);
            else game.PrepareKnowledge();
            RestoredTick = mark.Tick;
            consumed = mark.Applied;
            nextMark = at;
            CheckMarks();
            ready = true;
        }

        private InvalidDataException Diverged(string message) =>
            new InvalidDataException($"Replay diverged at tick {Tick}, operation {Applied}. {message}");

        private void CheckMarks()
        {
            while (nextMark < match.Marks.Count)
            {
                var mark = match.Marks[nextMark];
                if (mark.Tick > Tick || mark.Applied > Applied) return;
                if (mark.Tick != Tick || mark.Applied != Applied) throw Diverged("Missed a verification point.");
                var hash = MatchRecording.Fingerprint(game);
                if (!hash.SequenceEqual(mark.Hash))
                    throw Diverged($"Expected {RecordedMatch.Hex(mark.Hash)}, got {RecordedMatch.Hex(hash)}.");
                if (mark.HasState && !mark.Digest().SequenceEqual(hash))
                    throw Diverged("Checkpoint bytes have changed.");
                if(mark.HasState) match.Knowledge.Remember(nextMark,game);
                ++nextMark;
            }
        }

        internal void Advance(int tick, int applied,CancellationToken token=default)
        {
#if CROSSING_CHECKS
            using var timing = Scenario.TimingReplay(this);
#endif
            if (!ready) Restore(0,token);
            // A failing command or fingerprint may already have advanced Tick
            // and Applied. Never reuse that position on a retry, even for a
            // request whose target now happens to match both counters.
            ready = false;
            while (Tick < tick || Applied < applied)
            {
                token.ThrowIfCancellationRequested();
                if (Applied < applied && match.InputTick(Applied) == Tick)
                {
                    var item = match.Input(Applied);
                    if(item.Origin is InputOrigin.Controller or InputOrigin.Player or InputOrigin.Host)
                    {
                        match.Dispatch(game,ref consumed,applied,token,checkCommand??=CheckMarks);
                        continue;
                    }
                    item.Validate(Applied, game.SeatCount);
                    switch (item.Origin)
                    {
                        case InputOrigin.Decision:
                            match.LoadDecision(Applied,game,Decisions??=new MatchRecording.DecisionReader());
                            break;
                        case InputOrigin.IdleStep:
                            game.Step();
                            if (Tick != item.Tick) throw Diverged("A held step advanced.");
                            break;
                        case InputOrigin.Fixture:
                            var previous=game.CaptureKnowledge();
                            Install(game.RestoreFixture(item,match,out var replaced),item.Data!.Length);
                            if (Tick != item.Tick) throw Diverged("A fixture changed the simulation clock.");
                            game.RestoreKnowledge(previous,replaced);
                            break;
                        default: throw Diverged("Unexpected journal entry.");
                    }
                    ++consumed;
                }
                else
                {
                    int before = Tick;
                    if (before >= tick) throw Diverged("Input tick is out of order.");
                    game.Step();
                    if (Tick != before + 1) throw Diverged("Simulation did not advance.");
                }
                CheckMarks();
            }
            ready = true;
        }
    }
}
